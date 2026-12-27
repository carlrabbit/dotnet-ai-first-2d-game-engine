using Engine.Gameplay.Examples;

// Discovery export of the reference compositions:
//   catalog <output.json>   the whole capability catalog
//   describe <capabilityId> one capability, to standard output
//   activities <output.json> every compiled activity graph
//   needs <output.json>      the needs composition's capability catalog
var game = new ReferenceGame();
switch (args)
{
    case ["catalog", var path]:
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, game.Capabilities.ToJson());
        Console.WriteLine($"{game.Capabilities.All.Count()} capabilities written to {Path.GetFullPath(path)}");
        return 0;
    case ["activities", var path]:
        var activities = new ActivityWorld().Runtime.Describe();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, activities.ToJson());
        Console.WriteLine($"{activities.Activities.Length} activities written to {Path.GetFullPath(path)}");
        return 0;
    case ["needs", var path]:
        var needs = new NeedsWorld().Capabilities;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, needs.ToJson());
        Console.WriteLine($"{needs.All.Count()} capabilities written to {Path.GetFullPath(path)}");
        return 0;
    case ["describe", var id] when game.Capabilities.TryFind(id, out _):
        Console.Write(game.Capabilities.ToJson(id));
        return 0;
    default:
        Console.Error.WriteLine("usage: catalog <output.json> | describe <capabilityId> | activities <output.json> | needs <output.json>");
        Console.Error.WriteLine($"capabilities: {string.Join(", ", game.Capabilities.All.Select(c => c.Id))}");
        return 2;
}
