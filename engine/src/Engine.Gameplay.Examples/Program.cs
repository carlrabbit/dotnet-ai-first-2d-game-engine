using Engine.Gameplay.Examples;

// Discovery export of the reference compositions:
//   catalog <output.json>   the whole capability catalog
//   describe <capabilityId> one capability, to standard output
var game = new ReferenceGame();
switch (args)
{
    case ["catalog", var path]:
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, game.Capabilities.ToJson());
        Console.WriteLine($"{game.Capabilities.All.Count()} capabilities written to {Path.GetFullPath(path)}");
        return 0;
    case ["describe", var id] when game.Capabilities.TryFind(id, out _):
        Console.Write(game.Capabilities.ToJson(id));
        return 0;
    default:
        Console.Error.WriteLine("usage: catalog <output.json> | describe <capabilityId>");
        Console.Error.WriteLine($"capabilities: {string.Join(", ", game.Capabilities.All.Select(c => c.Id))}");
        return 2;
}
