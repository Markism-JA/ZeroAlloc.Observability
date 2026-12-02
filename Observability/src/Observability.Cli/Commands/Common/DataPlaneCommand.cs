using Observability.Reader.Discovery;
using Spectre.Console.Cli;

namespace Observability.Cli.Commands.Common;

public abstract class DataPlaneCommand<TSettings> : Command<TSettings>
    where TSettings : ObservabilitySettings
{
    protected sealed override int Execute(
        CommandContext context,
        TSettings settings,
        CancellationToken cancellationToken
    )
    {
        using var obsContext = ObservabilityContext.Create(settings);

        // Pre-poll topology to discover existing active nodes
        Span<NodeTransition> transitions = stackalloc NodeTransition[obsContext.Session.MaxNodes];
        obsContext.Session.PollTopology(transitions);

        return Execute(context, settings, obsContext, cancellationToken);
    }

    /// <summary>
    /// Executes command logic with a configured session, schema context, and cancellation token.
    /// </summary>
    protected abstract int Execute(
        CommandContext context,
        TSettings settings,
        ObservabilityContext obsContext,
        CancellationToken cancellationToken
    );
}
