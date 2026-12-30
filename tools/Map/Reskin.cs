using ValveKeyValue;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.ResourceTypes;

record SpanMaterial(string name, int count);
record Change(string path, int mesh, int draw, string old, SpanMaterial[] groups, Dictionary<int, float[]> uv);

sealed class Reskin
{
    readonly Dictionary<string, Change[]> changes;
    readonly Dictionary<string, ulong> materialIds;
    readonly Dictionary<string, Dictionary<int, List<int>>> fragments = [];
    readonly HashSet<string> patched = [];
    public HashSet<string> Materials { get; } = [];
    public int Skies { get; private set; }
    public int RemappedFragments { get; private set; }

    public Reskin(Change[] plan, string referenceModel)
    {
        changes = plan.GroupBy(c => c.path).ToDictionary(g => g.Key, g => g.ToArray());
        using var r = new Resource();
        r.Read(referenceModel);
        materialIds = r.ExternalReferences!.ResourceRefInfoList.ToDictionary(x => x.Name, x => x.Id);
        foreach (var m in plan.SelectMany(c => c.groups).Select(g => g.name))
            if (!materialIds.ContainsKey(m)) throw new InvalidDataException($"Missing compiled material {m}");
    }

    // Repack only edited blocks. Keep the original bytes for collision data,
    // model skeletons, index buffers, and all other compiled data.
    internal static byte[] Replace(Resource resource, byte[] input, Dictionary<Block, byte[]> edits)
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        if (input.Length != resource.FileSize || BitConverter.ToUInt32(input, 8) != 8)
            throw new InvalidDataException("Unexpected resource header or streaming data");
        writer.Write(input, 0, 16 + resource.Blocks.Count * 12);
        for (int i = 0; i < resource.Blocks.Count; i++)
        {
            var block = resource.Blocks[i];
            while (file.Position % 16 != 0) writer.Write((byte)0);
            var offset = (int)file.Position;
            if (edits.TryGetValue(block, out var updated)) writer.Write(updated);
            else writer.Write(input, (int)block.Offset, (int)block.Size);
            var end = (int)file.Position;
            file.Position = 20 + 12 * i;
            writer.Write(offset - (int)file.Position);
            writer.Write(end - offset);
            file.Position = end;
        }
        file.Position = 0;
        writer.Write((uint)file.Length);
        return file.ToArray();
    }

    internal static byte[] Encode(Block b)
    {
        using var bytes = new MemoryStream();
        b.Serialize(bytes);
        return bytes.ToArray();
    }

    static void Set(KVObject obj, string key, KVObject value)
    {
        value.Flag = obj[key].Flag;
        obj[key] = value;
    }

    static void Project(Resource r, Mesh mesh, KVObject ctrl, KVObject draw, Change change,
                        Dictionary<Block, byte[]> edits)
    {
        if (change.uv.Count == 0) return;
        foreach (var entry in draw["m_vertexBuffers"].Elements)
        {
            var index = entry["m_hBuffer"].ToInt32();
            var vb = mesh.VBIB.VertexBuffers[index];
            foreach (var field in vb.InputLayoutFields)
            {
                if (field.SemanticName != "TEXCOORD" || field.SemanticIndex != 0) continue;
                if (field.Format is not (DXGI_FORMAT.R32G32_FLOAT or DXGI_FORMAT.R16G16_SNORM)
                    || entry["m_nBindOffsetBytes"].ToInt32() != 0)
                    throw new InvalidDataException($"Unexpected texcoord layout in {change.path}");
                var info = ctrl["m_vertexBuffers"][index];
                var block = r.Blocks[info["m_nBlockIndex"].ToInt32()];
                if (!edits.TryGetValue(block, out var data))
                {
                    data = vb.Data.ToArray();
                    edits.Add(block, data);
                    info["m_bMeshoptCompressed"] = false;
                    info["m_bCompressedZSTD"] = false;
                    if (data.Length != info["m_nElementCount"].ToInt32() * info["m_nElementSizeInBytes"].ToInt32())
                        throw new InvalidDataException("Bad vertex buffer size");
                }
                foreach (var (ix, uv) in change.uv)
                {
                    var p = checked((int)(ix * vb.ElementSizeInBytes + field.Offset));
                    if (field.Format == DXGI_FORMAT.R16G16_SNORM)
                    {
                        for (int k = 0; k < 2; k++)
                        {
                            var number = checked((short)Math.Round(Math.Clamp(uv[k], -1f, 1f) * 32767f));
                            BitConverter.TryWriteBytes(data.AsSpan(p + 2 * k, 2), number);
                        }
                    }
                    else
                    {
                        BitConverter.TryWriteBytes(data.AsSpan(p, 4), uv[0]);
                        BitConverter.TryWriteBytes(data.AsSpan(p + 4, 4), uv[1]);
                    }
                }
                return;
            }
        }
        throw new InvalidDataException("Missing UVs");
    }

    public byte[] ModelBytes(string path, byte[] source)
    {
        if (!changes.TryGetValue(path, out var plan)) return source;
        using var r = new Resource();
        r.Read(new MemoryStream(source));
        var model = (Model)r.DataBlock!;
        var ctrl = (BinaryKV3)r.GetBlockByType(BlockType.CTRL)!;
        var edits = new Dictionary<Block, byte[]>();
        var needed = new HashSet<string>();
        var aggregate = path.Contains("_agg_merge_");
        var map = new Dictionary<int, List<int>>();
        int applied = 0;
        foreach (var part in model.GetEmbeddedMeshes())
        {
            var mesh = part.Mesh;
            var selected = plan.Where(c => c.mesh == part.MeshIndex).ToDictionary(c => c.draw);
            var settings = ctrl.Data["embedded_meshes"].Elements.Single(s => s["m_nMeshIndex"].ToInt32() == part.MeshIndex);
            int id = 0, next = 0;
            foreach (var obj in mesh.Data["m_sceneObjects"].Elements)
            {
                var old = obj["m_drawCalls"].Elements;
                var bounds = obj["m_drawBounds"].Elements;
                var draws = KVObject.Array();
                var boxes = KVObject.Array();
                for (int i = 0; i < old.Count; i++, id++)
                {
                    var dc = old[i];
                    var previous = Mesh.GetMaterialName(dc);
                    if (aggregate) map.Add(id, []);
                    void Append(KVObject item)
                    {
                        if (aggregate) map[id].Add(next);
                        next++;
                        draws.Add(item);
                        if (bounds.Count > 0) boxes.Add(bounds[i]);
                        if (Mesh.GetMaterialName(item) is string name) needed.Add(name);
                    }
                    if (!selected.TryGetValue(id, out var change)) { Append(dc); continue; }
                    if (previous != change.old || change.groups.Sum(g => g.count) != dc["m_nIndexCount"].ToInt32())
                        throw new InvalidDataException($"Wrong map version at {path}, {id}: '{previous}' vs '{change.old}'; {dc["m_nIndexCount"]} vs {change.groups.Sum(g => g.count)}");
                    Project(r, mesh, settings, dc, change, edits);
                    int start = dc["m_nStartIndex"].ToInt32();
                    foreach (var g in change.groups)
                    {
                        var item = KVObject.Collection(dc.Children);
                        Set(item, dc.ContainsKey("m_material") ? "m_material" : "m_pMaterial", g.name);
                        if (change.groups.Length > 1)
                        {
                            // A meshlet may span multiple old materials. Use the
                            // existing indexed triangles for each contiguous span.
                            item["m_nStartIndex"] = start;
                            item["m_nIndexCount"] = g.count;
                            item["m_nNumMeshlets"] = 0;
                            item["m_nFirstMeshlet"] = 0;
                            start += g.count;
                        }
                        Append(item);
                        Materials.Add(g.name);
                    }
                    applied++;
                }
                if (selected.Count > 0)
                {
                    obj["m_drawCalls"] = draws;
                    obj["m_drawBounds"] = boxes;
                }
            }
            if (selected.Count > 0) edits[mesh] = Encode(mesh);
        }
        if (applied != plan.Length) throw new InvalidDataException("Missing mesh " + path);
        if (aggregate && map.Values.Any(x => x.Count != 1)) fragments.Add(path[..^2], map);
        if (plan.Any(c => c.uv.Count > 0)) edits[ctrl] = Encode(ctrl);
        var refs = r.ExternalReferences!;
        foreach (var name in needed.Where(materialIds.ContainsKey).Order())
            refs.ResourceRefInfoList.Add(new() { Name = name, Id = materialIds[name] });
        // Keep references needed by skins, if present.
        if (!model.Data.TryGetValue("m_materialGroups", out var skins) || skins.Count == 0)
            refs.ResourceRefInfoList.RemoveAll(e => e.Name.EndsWith(".vmat") && !needed.Contains(e.Name));
        edits[refs] = Encode(refs);
        var data = Replace(r, source, edits);
        using var original = new Resource();
        original.Read(new MemoryStream(source));
        CheckModel(original, data, plan);
        patched.Add(path);
        return data;
    }

    static void CheckModel(Resource before, byte[] result, Change[] changes)
    {
        using var r = new Resource();
        r.Read(new MemoryStream(result));
        var after = ((Model)r.DataBlock!).GetEmbeddedMeshes().ToDictionary(p => p.MeshIndex, p => p.Mesh);
        foreach (var part in ((Model)before.DataBlock!).GetEmbeddedMeshes())
        {
            var a = part.Mesh;
            var b = after[part.MeshIndex];
            var plan = changes.Where(c => c.mesh == part.MeshIndex).ToDictionary(c => c.draw);
            var expected = new List<SpanMaterial>();
            int i = 0;
            foreach (var d in a.Data["m_sceneObjects"].Elements.SelectMany(s => s["m_drawCalls"].Elements))
            {
                if (plan.TryGetValue(i++, out var e)) expected.AddRange(e.groups);
                else expected.Add(new(Mesh.GetMaterialName(d)!, d["m_nIndexCount"].ToInt32()));
            }
            var draws = b.Data["m_sceneObjects"].Elements.SelectMany(s => s["m_drawCalls"].Elements).ToList();
            if (!expected.SequenceEqual(draws.Select(d => new SpanMaterial(Mesh.GetMaterialName(d)!, d["m_nIndexCount"].ToInt32()))))
                throw new InvalidDataException("Draw list changed during serialization");
            for (int j = 0; j < a.VBIB.IndexBuffers.Count; j++)
                if (!a.VBIB.IndexBuffers[j].Data.SequenceEqual(b.VBIB.IndexBuffers[j].Data))
                    throw new InvalidDataException("Triangle indices changed");
            for (int j = 0; j < a.VBIB.VertexBuffers.Count; j++)
            {
                var old = a.VBIB.VertexBuffers[j];
                var updated = b.VBIB.VertexBuffers[j];
                var layout = old.InputLayoutFields;
                if (old.Data.SequenceEqual(updated.Data)) continue;
                var field = layout.Single(f => f.SemanticName == "TEXCOORD" && f.SemanticIndex == 0);
                int width = field.Format == DXGI_FORMAT.R16G16_SNORM ? 4 : 8;
                var original = old.Data.ToArray();
                for (int k = 0; k < old.ElementCount; k++)
                {
                    var off = (int)(k * old.ElementSizeInBytes + field.Offset);
                    updated.Data.AsSpan(off, width).CopyTo(original.AsSpan(off, width));
                }
                if (!original.SequenceEqual(updated.Data)) throw new InvalidDataException("Non-UV vertex data changed");
            }
        }
    }

    public byte[] NodeBytes(byte[] source)
    {
        using var r = new Resource();
        r.Read(new MemoryStream(source));
        var node = (WorldNode)r.DataBlock!;
        foreach (var obj in node.Data["m_aggregateSceneObjects"].Elements)
        {
            var name = obj["m_renderableModel"].ToString();
            if (!fragments.Remove(name, out var indices)) continue;
            var ordered = KVObject.Array();
            foreach (var f in obj["m_aggregateMeshes"].Elements)
            {
                if (f["m_bHasTransform"].ToBoolean() || f["m_nLODSetupIndex"].ToInt32() != -1)
                    throw new InvalidDataException("Unexpected transform or LOD in " + name);
                foreach (var k in indices[f["m_nDrawCallIndex"].ToInt32()])
                {
                    var copy = KVObject.Collection(f.Children);
                    copy["m_nDrawCallIndex"] = k;
                    ordered.Add(copy);
                }
            }
            if (ordered.Count != indices.Values.Sum(x => x.Count)) throw new InvalidDataException("Fragment count mismatch");
            obj["m_aggregateMeshes"] = ordered;
            RemappedFragments++;
        }
        var result = Replace(r, source, new() { { node, Encode(node) } });
        using var check = new Resource();
        check.Read(new MemoryStream(result));
        _ = ((WorldNode)check.DataBlock!).Data["m_aggregateSceneObjects"].Count;
        return result;
    }

    public byte[] EntityBytes(byte[] source, DoorSounds? doors)
    {
        using var r = new Resource();
        r.Read(new MemoryStream(source));
        var ents = (EntityLump)r.DataBlock!;
        doors?.PatchEntities(ents);
        var sky = "materials/blahhh_go/skybox/skybox_blahhh_go.vmat";
        var changes = 0;
        foreach (var kv in ents.Data["m_entityKeyValues"].Elements)
        {
            var obj = kv["keyValues3Data"]["values"];
            if (!obj.TryGetValue("classname", out var c) || c.ToString() != "env_sky") continue;
            Set(obj, "skyname", sky);
            changes++;
        }
        if (changes != 1) throw new InvalidDataException("Expected one env_sky per map");
        Materials.Add(sky);
        Skies++;
        var result = Replace(r, source, new() { { ents, Encode(ents) } });
        using var check = new Resource();
        check.Read(new MemoryStream(result));
        if (check.DataBlock!.ToString() != ents.ToString()) throw new InvalidDataException("Entity data changed during serialization");
        return result;
    }

    public void Complete()
    {
        if (fragments.Count != 0 || !patched.SetEquals(changes.Keys) || Skies != 2)
            throw new InvalidDataException($"Missing fragments {string.Join(',', fragments.Keys)}, models or skies");
    }
}

