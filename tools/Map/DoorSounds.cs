using System.Globalization;
using ValveKeyValue;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.ResourceTypes;

sealed class DoorSounds
{
    internal const string Library = "soundevents/soundevents_addon.vsndevts_c";
    const string Sample = "sounds/blah_nmh_scream1.vsnd";
    const string Original = "blahhh.nmh_scream1.vent";
    static readonly int[] Radii = [400, 350, 350];
    readonly Dictionary<string, (float[] position, int radius)> sources = [];

    // Only the three trigger_multiple doors use this clip. The BombExplode
    // output plays a different sound intentionally addressed to all players.
    static IEnumerable<(KVObject point, KVObject input, string name, int radius)> Doors(EntityLump lump)
    {
        var entities = lump.Data["m_entityKeyValues"].Elements;
        for (int i = 0; i < Radii.Length; i++)
        {
            var target = $"[PR#]baby{i + 1}sfx";
            var point = entities.Select(e => e["keyValues3Data"]["values"])
                .Single(v => v.TryGetValue("targetname", out var n) && n.ToString() == target);
            var input = entities.SelectMany(e => e["m_connections"].Elements)
                .Single(c => c["m_targetName"].ToString() == target);
            if (input["m_outputName"].ToString() != "OnTrigger")
                throw new InvalidDataException($"Unexpected trigger for {target}");
            yield return (point, input, $"blahhh.nmh_scream{i + 1}.vent", Radii[i]);
        }
    }

    static float[] Position(KVObject point) => point["origin"].ToString().Split(' ')
        .Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();

    internal void PatchEntities(EntityLump lump)
    {
        foreach (var (point, input, name, radius) in Doors(lump))
        {
            if (point["classname"].ToString() != "ambient_generic" || point["message"].ToString() != Original ||
                point["radius"].ToInt32() != radius || input["m_inputName"].ToString() != "PlaySound")
                throw new InvalidDataException($"Unexpected door sound source for {name}");
            sources.Add(name, (Position(point), radius));
            // Preserve the original point transform, target name and Hammer ID.
            foreach (var key in point.Keys.Except(["origin", "angles", "scales", "targetname",
                                                  "hammerUniqueId", "useLocalOffset", "classname"]).ToArray())
                point.Remove(key);
            point["classname"] = "point_soundevent";
            point.Add("soundName", name);
            point.Add("entityIndexSelection", "0");
            point.Add("startOnSpawn", false);
            point.Add("toLocalPlayer", false);
            point.Add("stopOnNew", true);
            point.Add("saveAndRestore", false);
            input["m_inputName"] = "StartSound";
            input["m_overrideParam"] = "";
        }
    }

    // CS2's csgo_mega sound stack multiplies the volume by this curve.
    // The endpoint has zero gain and a flat tangent, as in stock door events.
    static KVObject Knot(float distance, float gain) => KVObject.Array([distance, gain, 0f, 0f, 2f, 3f]);

    internal byte[] PatchEvents(byte[] source)
    {
        using var r = new Resource();
        r.Read(new MemoryStream(source));
        var events = (BinaryKV3)r.DataBlock!;
        var edit = (ResourceEditInfo2)r.EditInfo!;
        var names = edit.Data?.Root["m_SubassetDefinitions"]["soundevent"]
            ?? throw new InvalidDataException("Missing sound event definitions");
        var original = events.Data[Original];
        if (sources.Count != Radii.Length || original["vsnd_files_track_01"].ToString() != Sample)
            throw new InvalidDataException("Unexpected scream sound library");
        foreach (var (name, (position, radius)) in sources)
        {
            var ev = KVObject.Collection(original.Children);
            ev.Add("mixgroup", "World");
            ev.Add("position", KVObject.Array(position.Select(x => (KVObject)x)));
            ev.Add("use_world_position", true);
            ev.Add("position_relative_to_player", false);
            ev.Add("use_distance_volume_mapping_curve", true);
            ev.Add("distance_volume_mapping_curve", KVObject.Array([Knot(0, 1), Knot(radius, 0)]));
            events.Data.Root[name] = ev;
            if (name != Original) names.Add(name);
        }
        return Reskin.Replace(r, source, new() { { events, Reskin.Encode(events) }, { edit, Reskin.Encode(edit) } });
    }

    internal static void Check(Package pak)
    {
        pak.ReadEntry(pak.FindEntry("maps/blahhh/entities/default_ents.vents_c")!, out var entities);
        pak.ReadEntry(pak.FindEntry(Library)!, out var library);
        using var map = new Resource();
        using var bank = new Resource();
        map.Read(new MemoryStream(entities));
        bank.Read(new MemoryStream(library));
        var names = ((ResourceEditInfo2)bank.EditInfo!).SubassetDefinitions?["soundevent"]
            ?? throw new InvalidDataException("Missing sound event definitions");
        if (pak.FindEntry(Sample + "_c") == null) throw new InvalidDataException($"Missing {Sample}");
        foreach (var (point, input, name, radius) in Doors((EntityLump)map.DataBlock!))
        {
            if (point["classname"].ToString() != "point_soundevent" ||
                point["soundName"].ToString() != name || point["toLocalPlayer"].ToBoolean() ||
                point["startOnSpawn"].ToBoolean() || !point["stopOnNew"].ToBoolean() ||
                input["m_inputName"].ToString() != "StartSound" || input["m_overrideParam"].ToString() != "")
                throw new InvalidDataException($"Invalid door trigger or emitter for {name}");

            var ev = ((BinaryKV3)bank.DataBlock!).Data[name];
            if (!names.Contains(name) || ev["type"].ToString() != "csgo_mega" ||
                ev["vsnd_files_track_01"].ToString() != Sample || ev["volume"].ToSingle() != 1 ||
                !ev["use_world_position"].ToBoolean() || ev["position_relative_to_player"].ToBoolean() ||
                !ev["position"].ToArray<float>().SequenceEqual(Position(point)))
                throw new InvalidDataException($"Invalid spatial sound for {name}");

            var curve = ev["distance_volume_mapping_curve"].Elements;
            if (!ev["use_distance_volume_mapping_curve"].ToBoolean() || curve.Count != 2 ||
                !curve[0].ToArray<float>().SequenceEqual([0, 1, 0, 0, 2, 3]) ||
                !curve[1].ToArray<float>().SequenceEqual([radius, 0, 0, 0, 2, 3]))
                throw new InvalidDataException($"Expected {name} to fade to zero at {radius} units");
        }
        Console.WriteLine($"Verified three door triggers and sound cutoffs at {string.Join(", ", Radii)} units");
    }
}
