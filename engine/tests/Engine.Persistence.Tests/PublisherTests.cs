using System.Diagnostics;

namespace Engine.Persistence.Tests;

/// <summary>Two processes with a session each publish to one destination.</summary>
public class PublisherTests
{
    [Test]
    public async Task A_second_process_is_refused_while_the_first_owns_the_destination()
    {
        using var folder = new Folder();
        var shared = folder.File("shared.save");
        var previous = new Field().Add(100).SaveOnce(folder, "shared.save");
        var before = await File.ReadAllBytesAsync(previous);

        using var held = ChildProcess.Start("publish-held", folder.Root);
        Process? other = null;
        try
        {
            Appeared(folder.File("held"), held);
            var temporary = Directory.GetFiles(folder.Root, "shared.save.*.tmp").Single();
            var copy = new FileInfo(temporary).Length;

            other = ChildProcess.Start("publish-other", folder.Root);
            Appeared(folder.File("other-one.first"), other);

            // Refused, with the destination, the first one's copy and its lock file as they were.
            await Assert.That(await File.ReadAllTextAsync(folder.File("other-one.first"))).IsEqualTo("Failed file.locked");
            await Assert.That(await File.ReadAllBytesAsync(shared)).IsEquivalentTo(before);
            await Assert.That(Directory.GetFiles(folder.Root, "shared.save.*.tmp")).IsEquivalentTo([temporary]);
            await Assert.That(new FileInfo(temporary).Length).IsEqualTo(copy);
            await Assert.That(File.Exists(shared + ".lock")).IsTrue();

            // The first publishes what it selected.
            await File.WriteAllTextAsync(folder.File("release"), "release");
            Ended(held);
            await Assert.That(await File.ReadAllTextAsync(folder.File("held-one.first"))).IsEqualTo("Saved ");
            await Selected(folder, "held-one");

            // Then the second one can, and what is there is its later point.
            await File.WriteAllTextAsync(folder.File("again"), "again");
            Ended(other);
            await Assert.That(await File.ReadAllTextAsync(folder.File("other-one.second"))).IsEqualTo("Saved ");
            await Selected(folder, "other-one");
            // Nothing of either publication is left beside it.
            await Assert.That(Directory.GetFiles(folder.Root).Where(f => f.EndsWith(".tmp") || f.EndsWith(".lock"))).IsEmpty();
        }
        finally
        {
            foreach (var process in new[] { held, other })
            {
                if (process is { HasExited: false })
                {
                    process.Kill();
                    process.WaitForExit();
                }
            }

            other?.Dispose();
        }
    }

    private static async Task Selected(Folder folder, string name)
    {
        var loaded = Saves.Loaded(folder.File("shared.save"), () => new Field());
        var expected = await File.ReadAllTextAsync(folder.File(name + ".expected"));
        await Assert.That(Dumps.Differences(expected, WorldDump.Of(loaded.Clock))).IsEqualTo("");
    }

    private static void Appeared(string path, Process process)
    {
        var started = Stopwatch.StartNew();
        while (!File.Exists(path))
        {
            if (process.HasExited || started.Elapsed > TimeSpan.FromSeconds(60))
            {
                throw new InvalidOperationException($"'{Path.GetFileName(path)}' did not appear.");
            }

            Thread.Sleep(5);
        }

        // Written whole before it is read.
        Thread.Sleep(100);
    }

    private static void Ended(Process process)
    {
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)) || process.ExitCode != 0)
        {
            throw new InvalidOperationException("A publisher did not end well.");
        }
    }
}
