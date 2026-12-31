using System.Globalization;
using ControlHome.Application.Auditing;
using ControlHome.Application.Devices;
using ControlHome.Application.Realtime;
using ControlHome.Application.Security;
using ControlHome.Domain.Automations;
using Microsoft.Extensions.DependencyInjection;

namespace ControlHome.Application.Automations;

/// <summary>
/// Sends a scene's commands through <see cref="DeviceCommandService"/> and waits for all of them. Devices get theirs side by
/// side; the commands of one endpoint go one after the other, in the scene's order.
/// </summary>
public sealed class SceneRunner(IServiceScopeFactory scopes)
{
    /// <param name="principal">A system principal: it decides whether safety-critical commands may go out.</param>
    /// <param name="touching">Called with each endpoint right before it gets a command.</param>
    public async Task<IReadOnlyList<SceneCommandResultDto>> RunAsync(
        IReadOnlyList<SceneCommand> commands,
        CommandPrincipal principal,
        CommandOrigin origin,
        Action<Guid>? touching,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var results = new SceneCommandResultDto[commands.Count];
        await Task.WhenAll(commands
            .Select((command, index) => (Command: command, Index: index))
            .GroupBy(c => c.Command.EndpointId)
            .Select(async endpoint =>
            {
                foreach (var (command, index) in endpoint)
                {
                    touching?.Invoke(command.EndpointId);
                    var code = await SendAsync(
                        scopes,
                        command.EndpointId,
                        new CommandRequest(command.CapabilityId, command.Command, command.Arguments, null),
                        principal,
                        origin,
                        cancellationToken).ConfigureAwait(false);
                    results[index] = new SceneCommandResultDto(index, command.EndpointId, code is null or ErrorSuperseded, code);
                }
            })).ConfigureAwait(false);
        return results;
    }

    /// <summary>A newer command for the same control replaced it before it was sent: the newer one counts, nothing failed.</summary>
    internal const string ErrorSuperseded = Common.ErrorCodes.CommandsSuperseded;

    /// <summary>Sends one command and waits until it is confirmed; the error code when it is not.</summary>
    internal static async Task<string?> SendAsync(
        IServiceScopeFactory scopes,
        Guid endpointId,
        CommandRequest request,
        CommandPrincipal principal,
        CommandOrigin origin,
        CancellationToken cancellationToken)
    {
        Task<CommandStatusDto> completion;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var submitted = await scope.ServiceProvider.GetRequiredService<DeviceCommandService>()
                .SubmitAsync(endpointId, request, principal, origin, cancellationToken)
                .ConfigureAwait(false);
            if (submitted.IsFailure)
            {
                return submitted.Error.Code;
            }

            completion = submitted.Value.Completion;
        }

        var status = await completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        return status.Status switch
        {
            CommandStatuses.Confirmed => null,
            CommandStatuses.Superseded => ErrorSuperseded,
            _ => status.Code ?? Common.ErrorCodes.CommandsFailed,
        };
    }

    internal static string IdOf(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>The audit actor of a scene or automation that runs by itself.</summary>
    internal static AuditActorSnapshot SystemActor(string name) => new(Domain.Auditing.AuditActorType.System, null, name, null);
}
