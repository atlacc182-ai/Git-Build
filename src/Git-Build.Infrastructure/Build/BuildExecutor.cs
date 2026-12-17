using GitBuild.Core.Models;
using GitBuild.Core.Services;
using GitBuild.Infrastructure.Process;

namespace GitBuild.Infrastructure.Build;

public sealed class BuildExecutor(ProcessRunner runner) : IBuildExecutor
{
    public async Task<int> ExecuteAsync(IEnumerable<CommandSpec> commands, IProgress<BuildEvent> progress, CancellationToken cancellationToken)
    {
        var commandList = commands.ToArray();
        foreach (var command in commandList)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var exitCode = await runner.RunAsync(command, progress, cancellationToken).ConfigureAwait(false);
            if (exitCode == 0)
            {
                continue;
            }

            if (exitCode != 0)
            {
                return exitCode;
            }
        }

        return 0;
    }
}

