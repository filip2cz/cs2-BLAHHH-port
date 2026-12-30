using System.Text.Json;
using ValvePak;
using ValveResourceFormat;

const string build = ".build";
const string stem = "blahhh";
string[] maps = [stem, stem + "_skybox"];
if (args.Length != 1) throw new ArgumentException("Expected extract, pack, check or dump");
if (args[0] == "check" || args[0] == "dump")
{
    using var main = Open("dist/blahhh.vpk");
    using var scene = Open("dist/blahhh_skybox.vpk");
    main.Verify();
    scene.Verify();
    Validate.PackageData(main, scene, args[0] == "dump");
    return;
}
if (args[0] is not ("extract" or "pack")) throw new ArgumentException("Unknown command");
using var outer = Open(Environment.GetEnvironmentVariable("MAP_REMAKE")!);
if (args[0] == "extract")
{
    foreach (var map in maps)
    {
        outer.ReadEntry(outer.FindEntry("maps/" + map + ".vpk")!, out var b);
        File.WriteAllBytes($"{build}/{map}.vpk", b);
        using var pak = Open($"{build}/{map}.vpk");
        Inspect.Export(pak, build + (map == stem ? "/base" : "/sky"));
    }
    return;
}
var compiled = Environment.GetEnvironmentVariable("TEXTURE_OUTPUT")!;
var changes = JsonSerializer.Deserialize<Change[]>(File.ReadAllText($"{build}/changes.json"))!;
var patch = new Reskin(changes, Path.Combine(compiled, "models/blahhh_go/refs.vmdl_c"));
var doors = new DoorSounds();
using var output = new Package();
using var skybox = new Package();
var unchanged = new Dictionary<string, uint>();
foreach (var map in maps)
{
    using var pak = Open($"{build}/{map}.vpk");
    var dest = map == stem ? output : skybox;
    foreach (var e in Entries(pak).OrderBy(e => e.GetFullPath().EndsWith(".vwnod_c")))
    {
        string path = e.GetFullPath();
        pak.ReadEntry(e, out var data);
        byte[] bytes;
        try
        {
            bytes = Path.GetExtension(path) switch
            {
                ".vmdl_c" => patch.ModelBytes(path, data),
                ".vents_c" => patch.EntityBytes(data, map == stem ? doors : null),
                ".vwnod_c" when map == stem => patch.NodeBytes(data),
                _ => data
            };
        }
        catch (Exception ex) { throw new InvalidDataException(path, ex); }
        if (ReferenceEquals(bytes, data)) unchanged.Add(path, e.CRC32);
        if (dest.FindEntry(path) != null) throw new InvalidDataException($"Duplicate: {path}");
        dest.AddFile(path, bytes, false);
    }
}
patch.Complete();
Console.WriteLine($"{patch.Materials.Count} materials, {patch.RemappedFragments} adjusted aggregate models, {patch.Skies} skies");
foreach (var e in Entries(outer))
{
    string path = e.GetFullPath();
    if (path.StartsWith("materials/") || path.EndsWith(".vpk") || path == "addoninfo.txt") continue;
    outer.ReadEntry(e, out var data);
    if (path == DoorSounds.Library) data = doors.PatchEvents(data);
    else unchanged.Add(path, e.CRC32);
    output.AddFile(path, data, false);
}
var dependencies = new SortedSet<string>();
foreach (string name in patch.Materials.Order())
{
    string path = name + "_c";
    var source = Path.Combine(compiled, path);
    using var r = new Resource();
    r.Read(source);
    foreach (var reference in r.ExternalReferences!.ResourceRefInfoList)
    {
        if (reference.Name.StartsWith("materials/blahhh_go/")) dependencies.Add(reference.Name + "_c");
    }
    output.AddFile(path, File.ReadAllBytes(source), false);
}
foreach (var path in dependencies) output.AddFile(path, File.ReadAllBytes(Path.Combine(compiled, path)), false);
Directory.CreateDirectory("dist");
using (var dest = File.Create($"{build}/candidate.vpk")) output.Write(dest);
using (var dest = File.Create($"{build}/candidate_skybox.vpk")) skybox.Write(dest);
using (var testSky = Open($"{build}/candidate_skybox.vpk"))
using (var test = Open($"{build}/candidate.vpk"))
{
    test.Verify();
    testSky.Verify();
    DoorSounds.Check(test);
    foreach (var (name, crc) in unchanged)
        if ((test.FindEntry(name) ?? testSky.FindEntry(name))?.CRC32 != crc) throw new InvalidDataException("Unexpected change to " + name);
    foreach (var name in dependencies)
        if (test.FindEntry(name) == null) throw new InvalidDataException("Missing dependency " + name);
    Console.WriteLine($"{dependencies.Count} textures, {Entries(test).Count() + Entries(testSky).Count()} VPK entries, {unchanged.Count} original files verified");
    File.WriteAllLines($"{build}/package.txt", Entries(test).Concat(Entries(testSky)).Select(e => e.GetFullPath()).Order());
}
File.Copy($"{build}/candidate.vpk", "dist/blahhh.vpk", true);
File.Copy($"{build}/candidate_skybox.vpk", "dist/blahhh_skybox.vpk", true);

static Package Open(string name)
{
    var p = new Package();
    p.Read(name);
    return p;
}

static IEnumerable<PackageEntry> Entries(Package p) => p.Entries!.Values.SelectMany(x => x);
