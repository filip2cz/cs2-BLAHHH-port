using System.Text.Json;
using System.Numerics;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.ResourceTypes;

static class Inspect
{
    internal static void Export(Package pak, string dir)
    {
        Directory.CreateDirectory(dir);
        using var json = File.CreateText(Path.Combine(dir, "draws.jsonl"));
        foreach (var ent in pak.Entries!.Values.SelectMany(v => v))
        {
            var path = ent.GetFullPath();
            if (!(path.EndsWith(".vmdl_c") || path.EndsWith(".vents_c") || path.EndsWith(".vwnod_c"))) continue;
            pak.ReadEntry(ent, out var b);
            using var r = new Resource(); r.Read(new MemoryStream(b));
            if (r.DataBlock is not Model model)
            {
                File.WriteAllText(Path.Combine(dir, Path.GetFileName(path) + ".txt"), r.DataBlock!.ToString());
                continue;
            }
            foreach (var mm in model.GetEmbeddedMeshes())
            {
                var mesh = mm.Mesh;
                var arrays = mesh.VBIB;
                int id = 0;
                foreach (var obj in mesh.Data["m_sceneObjects"].Elements)
                    foreach (var dc in obj["m_drawCalls"].Elements)
                    {
                        var idc = id++;
                        var name = Mesh.GetMaterialName(dc);
                        if (name == null) continue;
                        Vector3[]? xyz = null;
                        Vector2[]? uv = null;
                        string uvfmt = "";
                        foreach (var buf in dc["m_vertexBuffers"].Elements)
                        {
                            int idx = buf["m_hBuffer"].ToInt32();
                            var vb = arrays.VertexBuffers[idx];
                            foreach (var f in vb.InputLayoutFields)
                            {
                                if (f.SemanticName == "POSITION") xyz = VBIB.GetVector3AttributeArray(vb, f);
                                if (f.SemanticName == "TEXCOORD" && f.SemanticIndex == 0)
                                {
                                    uv = VBIB.GetVector2AttributeArray(vb, f);
                                    uvfmt = f.Format.ToString();
                                }
                            }
                        }
                        var ib = arrays.IndexBuffers[dc["m_indexBuffer"]["m_hBuffer"].ToInt32()];
                        var start = dc["m_nStartIndex"].ToInt32();
                        var count = dc["m_nIndexCount"].ToInt32();
                        var bv = dc["m_nBaseVertex"].ToInt32();
                        var indices = new int[count];
                        var vertices = new Dictionary<int, float[]>();
                        for (int i = 0; i < count; ++i)
                        {
                            var ix = bv + (ib.ElementSizeInBytes == 2 ? (int)BitConverter.ToUInt16(ib.Data, 2 * (start + i)) : BitConverter.ToInt32(ib.Data, 4 * (start + i)));
                            indices[i] = ix;
                            if (!vertices.ContainsKey(ix))
                            {
                                var v = xyz![ix];
                                var t = uv?[ix] ?? Vector2.Zero;
                                vertices[ix] = [v.X, v.Y, v.Z, t.X, t.Y];
                            }
                        }
                        json.WriteLine(JsonSerializer.Serialize(new { path, mm.MeshIndex, idc, name, uvfmt, vertices, indices }));
                    }
            }
        }
    }
}
