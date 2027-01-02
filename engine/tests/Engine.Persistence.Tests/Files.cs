using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>A directory of one test, removed with it.</summary>
internal sealed class Folder : IDisposable
{
    public Folder() => Directory.CreateDirectory(Root);

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "engine-persistence-" + Guid.NewGuid().ToString("N"));

    public string Recovery => Path.Combine(Root, "recovery");

    public string File(string name) => Path.Combine(Root, name);

    public PersistenceOptions Options(Action<string>? probe = null) => new()
    {
        RecoveryDirectory = Recovery,
        Build = "test",
        CaptureInterval = TimeSpan.Zero,
        Probe = probe,
        FirstRetry = TimeSpan.FromMilliseconds(20),
    };

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A test that failed may still hold a file; the system clears the temporary directory.
        }
    }
}

internal static class Saves
{
    /// <summary>Pumps until the state is as wanted.</summary>
    public static PersistenceStatus PumpUntil(this PersistenceSession session, Func<PersistenceStatus, bool> done)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var status = session.Pump();
            if (done(status))
            {
                return status;
            }

            if (started.Elapsed > TimeSpan.FromSeconds(30))
            {
                throw new InvalidOperationException($"Not reached: {status}");
            }

            Thread.Sleep(1);
        }
    }

    /// <summary>Pumps until the writer is idle and a point shows the current instant with nothing left over.</summary>
    public static PersistenceStatus Settle(this PersistenceSession session)
    {
        // Twice: the first capture after an outstanding one takes what changed in between.
        var first = session.PumpUntil(s => s is { Writer: WriterState.Idle, Point: > 0 });
        _ = first;
        return session.PumpUntil(s => s is { Writer: WriterState.Idle, Lag.Microseconds: 0 });
    }

    /// <summary>Saves the current instant and waits for the file.</summary>
    public static void Save(this PersistenceSession session, string path, bool expectSaved)
    {
        var ticket = session.Save(path);
        if (!session.Finish(ticket, TimeSpan.FromSeconds(30)) || (expectSaved && ticket.State != SaveState.Saved))
        {
            throw new InvalidOperationException($"The save is {ticket.State}: {ticket.Error}");
        }
    }

    /// <summary>Saves a game to a new file through a session of its own.</summary>
    public static string SaveOnce(this IPersistentGame game, Folder folder, string name = "game.save")
    {
        var path = folder.File(name);
        using var session = PersistenceSession.Attach(game, folder.Options());
        session.Save(path, expectSaved: true);
        session.End();
        return path;
    }

    public static TGame Loaded<TGame>(string path, Func<TGame> compose)
        where TGame : class, IPersistentGame
    {
        var result = SavedGame.Load(path, compose);
        return result.Game ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Issues));
    }
}

internal static class Dumps
{
    /// <summary>The lines only one of two dumps has; empty when they hold the same state.</summary>
    public static string Differences(string expected, string actual)
    {
        if (expected == actual)
        {
            return "";
        }

        var a = expected.Split('\n');
        var b = actual.Split('\n');
        var lines = a.Except(b).Take(6).Select(l => "was  " + l).Concat(b.Except(a).Take(6).Select(l => "now  " + l));
        var result = string.Join('\n', lines);
        return result.Length == 0 ? "the same lines in another number" : result;
    }
}
