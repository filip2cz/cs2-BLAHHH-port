using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;
using SkiaSharp;

static class Validate
{
    internal static void PackageData(Package pak, Package sky, bool dump)
    {
        DoorSounds.Check(pak);
        const string prefix = "materials/blahhh_go/";
        const string ctModel = "maps/blahhh/worldnodes/n0_lr0_agg_merge_primary_white_0.vmdl_c";
        int ctWhite = 0, ctMetal = 0;
        var materials = new HashSet<string>();
        var needed = new HashSet<string>();
        int shaders = 0, draws = 0, tris = 0;
        var dir = ".build/preview";
        if (dump)
        {
            Inspect.Export(pak, dir);
            Directory.CreateDirectory(dir + "/tex");
        }
        foreach (var source in new[] { pak, sky })
            foreach (var entry in source.Entries!.Values.SelectMany(x => x))
            {
                var name = entry.GetFullPath();
                if (dump && name is "maps/blahhh/worldnodes/n0.vwnod_c"
                    or "maps/blahhh/worldnodes/n0_lr0_agg_merge_blahhh_redgrid1_0.vmdl_c"
                    or "maps/blahhh/entities/baby1_2924.vmdl_c"
                    or "maps/blahhh/entities/default_ents.vents_c")
                {
                    source.ReadEntry(entry, out var sample);
                    File.WriteAllBytes(Path.Combine(dir, Path.GetFileName(name)), sample);
                }
                if (!(name.EndsWith(".vmdl_c") || name.StartsWith(prefix) && name.EndsWith(".vmat_c"))) continue;
                source.ReadEntry(entry, out var data);
                using var r = new Resource();
                r.Read(new MemoryStream(data));
                if (r.DataBlock is Model model)
                {
                    foreach (var part in model.GetEmbeddedMeshes())
                        foreach (var obj in part.Mesh.Data["m_sceneObjects"].Elements)
                            foreach (var dc in obj["m_drawCalls"].Elements)
                            {
                                var mat = Mesh.GetMaterialName(dc);
                                if (mat == null) continue;
                                if (name == ctModel)
                                {
                                    int count = dc["m_nIndexCount"].ToInt32() / 3;
                                    if (mat == prefix + "nippertextures/blah/nmb_white.vmat") ctWhite += count;
                                    else if (mat == prefix + "cs_italy/ironmetal01.vmat") ctMetal += count;
                                    else throw new InvalidDataException($"Unexpected CT spawn material {mat}");
                                }
                                if (mat.StartsWith("materials/blahhh_") && !mat.StartsWith(prefix))
                                    throw new InvalidDataException($"Unresolved remake material {mat} in {name}");
                                if (!mat.StartsWith(prefix)) continue;
                                if (!r.ExternalReferences!.ResourceRefInfoList.Any(refs => refs.Name == mat))
                                    throw new InvalidDataException($"Reference missing for {mat}");
                                needed.Add(mat + "_c");
                                draws++;
                                tris += dc["m_nIndexCount"].ToInt32() / 3;
                            }
                }
                else if (r.DataBlock is Material mat)
                {
                    materials.Add(name);
                    bool hasColor = false;
                    foreach (var (key, textureName) in mat.TextureParams)
                    {
                        if (!textureName.StartsWith(prefix)) continue;
                        var e = pak.FindEntry(textureName + "_c") ?? throw new InvalidDataException(textureName);
                        pak.ReadEntry(e, out var buf);
                        using var tex = new Resource();
                        tex.Read(new MemoryStream(buf));
                        var image = (Texture)tex.DataBlock!;
                        if (image.Width == 0 || image.Height == 0) throw new InvalidDataException(textureName);
                        if (key is "g_tColor" or "g_tLayer1Color" or "g_tSkyTexture" or "g_tTexture")
                        {
                            hasColor = true;
                            if (dump && !name.Contains("/skybox/"))
                            {
                                using var bitmap = image.GenerateBitmap();
                                using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                                File.WriteAllBytes(dir + "/tex/" + name[prefix.Length..^7].Replace('/', '_') + ".png", png.ToArray());
                            }
                        }
                    }
                    if (!hasColor && !name.Contains("water") && !name.Contains("/skybox/"))
                        throw new InvalidDataException($"Missing color texture: {name}");
                    shaders++;
                }
            }
        if (!needed.IsSubsetOf(materials)) throw new InvalidDataException("Missing materials");
        // Counts include the zero-area separators in the original index buffer.
        if (ctWhite != 272 || ctMetal != 6)
            throw new InvalidDataException($"Incomplete CT spawn: {ctWhite} white, {ctMetal} metal");
        Console.WriteLine($"Validated {shaders} materials, {draws} groups, {tris} retextured triangles");
    }
}

