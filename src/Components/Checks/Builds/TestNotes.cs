using spaice.dev.App.Base;
using VersionControl.Resolve;

namespace spaice.dev.Checks;

/// <summary>
/// Runs a project's commands for a check, and while its tests run, has it noted what its JavaScript functions are given (see
/// TestRecorder). The code map knows from then on what it could only guess. How the tests went never depends on it: what
/// doesn't pass with it is run again without it, and that is what counts.
/// </summary>
[Part]
public sealed class TestNotes(Solutions solutions)
{
    public async Task<(int? Code, List<string> Said)> Run(CheckRun run, string folder, string command)
    {
        var cancel = run.Cancel.Token;
        if (BuildsWith.DoesTest(command) && await Task.Run(() => Recorder(folder)) is { } recorder)
            using (recorder)
            {
                var (code, said) = await PlainCommand.Run(folder, command, cancel, unattended: true, recorder.Environment);
                if (code == 0 && solutions.Sol(run.Project) is { } s) await Task.Run(() => s.Learn(recorder));
                // What failed before any of the project's code ran in Node has nothing to do with the notes.
                if (code is null or 0 || cancel.IsCancellationRequested || !recorder.WasUsed) return (code, said);
            }
        return await PlainCommand.Run(folder, command, cancel, unattended: true);
    }

    private static TestRecorder? Recorder(string folder)
    {
        try { return TestRecorder.For(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
