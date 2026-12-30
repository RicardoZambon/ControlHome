using System.Globalization;
using System.Text.Json;
using ControlHome.Application.Abstractions;
using ControlHome.Application.Capabilities;
using ControlHome.Application.Common;
using ControlHome.Application.Security;
using ControlHome.Automation;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Devices;
using ControlHome.Domain.Homes;
using Microsoft.EntityFrameworkCore;

namespace ControlHome.Application.Automations;

/// <summary>What a check found: problems by path (like field errors), and the safety-critical commands in it.</summary>
/// <param name="Critical">What an Admin approves by saving it, with the commands of the scenes it uses.</param>
/// <param name="Allowed">All of them are allowed.</param>
public sealed record AutomationCheck(IReadOnlyList<AutomationProblemDto> Problems, IReadOnlyList<ApprovedCommand> Critical, bool Allowed)
{
    public bool SafetyCritical => Critical.Count > 0;

    /// <summary>What may be sent now: approved before, and safety-critical at the moment of the check.</summary>
    public IReadOnlyList<ApprovedCommand> Approved(IReadOnlyList<ApprovedCommand> approved) =>
        [.. approved.Where(a => Critical.Any(a.Covers))];

    /// <summary>The problems as 400 <c>validation.failed</c>, or <c>null</c> without any.</summary>
    public AppError? ToError() => Problems.Count == 0
        ? null
        : AppError.FieldErrors(Problems
            .GroupBy(p => p.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Code).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal));
}

/// <summary>
/// Checks scenes and automations against the devices, scenes and home that exist now. Saving refuses what it finds; reading
/// shows it (a device may be removed later).
/// </summary>
public sealed class AutomationChecker(IControlHomeDb db)
{
    private static readonly JsonElement _noArguments = JsonDocument.Parse("{}").RootElement.Clone();

    /// <summary>Loads what the given scenes and automations refer to; check any of them against the result.</summary>
    public async Task<Facts> LoadAsync(
        IReadOnlyCollection<IReadOnlyList<SceneCommand>> scenes,
        IReadOnlyCollection<AutomationDefinition> automations,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(automations);

        var home = await db.Homes.AsNoTracking().Select(h => new { h.Latitude, h.Longitude }).SingleOrDefaultAsync(cancellationToken);
        var sceneIds = automations
            .SelectMany(a => a.Actions ?? [])
            .OfType<SceneAction>()
            .Select(a => a.SceneId)
            .Distinct()
            .ToList();
        var used = sceneIds.Count == 0
            ? []
            : await db.Scenes.AsNoTracking().Where(s => sceneIds.Contains(s.Id)).ToListAsync(cancellationToken);
        var commandsByScene = used.ToDictionary(s => s.Id, s => s.GetCommands());

        var endpointIds = scenes.Concat(commandsByScene.Values).SelectMany(c => c ?? []).Where(c => c is not null).Select(c => c.EndpointId)
            .Concat(automations.SelectMany(EndpointsOf))
            .Distinct()
            .ToList();
        var rows = endpointIds.Count == 0
            ? []
            : await (from endpoint in db.Endpoints.AsNoTracking()
                     join device in db.Devices.AsNoTracking() on endpoint.DeviceId equals device.Id
                     where endpointIds.Contains(endpoint.Id)
                     select new
                     {
                         endpoint.Id,
                         device.DeviceClass,
                         IsPersonDevice = db.PersonTrackers.Any(t => db.Endpoints.Any(e => e.Id == t.EndpointId && e.DeviceId == device.Id)),
                         // The same rule as for a command: a protected control that is gone may be any of the others now.
                         RequiresPin = endpoint.RequiresPin
                             || device.Endpoints.Any(e => e.RequiresPin && e.Capabilities.All(c => c.Retired)),
                         Capabilities = endpoint.Capabilities
                             .Where(c => !c.Retired)
                             .Select(c => new { c.CapabilityId, c.ConstraintsJson, c.GenericDefinitionJson })
                             .ToList(),
                     })
                .ToListAsync(cancellationToken);
        var endpoints = rows.ToDictionary(
            r => r.Id,
            r => new EndpointFacts(
                r.DeviceClass,
                r.IsPersonDevice,
                r.RequiresPin,
                r.Capabilities.ToDictionary(
                    c => c.CapabilityId,
                    c => new CapabilityFacts(EndpointCapability.ResolveDefinition(c.CapabilityId, c.GenericDefinitionJson), Parse(c.ConstraintsJson)),
                    StringComparer.Ordinal)));
        var people = await db.People.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Shared, cancellationToken);
        return new Facts(endpoints, commandsByScene, people, home is { Latitude: not null, Longitude: not null });
    }

    private static IEnumerable<Guid> EndpointsOf(AutomationDefinition definition) =>
        (definition.Triggers ?? []).Select(TriggerMatcher.AttributeOf).OfType<AttributeRef>().Select(r => r.EndpointId)
            .Concat(SafeFlatten(definition.Condition).Select(c => c switch
            {
                StateCondition state => state.EndpointId,
                ThresholdCondition threshold => threshold.EndpointId,
                _ => Guid.Empty,
            }).Where(id => id != Guid.Empty))
            .Concat((definition.Actions ?? []).OfType<CommandAction>().Select(a => a.EndpointId));

    /// <summary>Like <see cref="AutomationReferences.Flatten"/>, for a tree a client sent: lists and items may be missing.</summary>
    private static IEnumerable<AutomationCondition> SafeFlatten(AutomationCondition? condition)
    {
        if (condition is null)
        {
            return [];
        }

        IReadOnlyList<AutomationCondition>? children = condition switch
        {
            AllCondition all => all.Conditions,
            AnyCondition any => any.Conditions,
            NotCondition not => [not.Condition],
            _ => [],
        };
        return (children ?? []).SelectMany(SafeFlatten).Prepend(condition);
    }

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null; // a connector bug: check against the definition alone
        }
    }

    public sealed record CapabilityFacts(CapabilityDefinition? Definition, JsonElement? Constraints);

    /// <param name="IsPersonDevice">It shows where a person is, so its values are hidden.</param>
    public sealed record EndpointFacts(string? DeviceClass, bool IsPersonDevice, bool RequiresPin, IReadOnlyDictionary<string, CapabilityFacts> Capabilities);

    /// <summary>The devices, scenes, people (with whether they share where they are) and home the checks run against.</summary>
    public sealed class Facts(
        IReadOnlyDictionary<Guid, EndpointFacts> endpoints,
        IReadOnlyDictionary<Guid, IReadOnlyList<SceneCommand>> scenes,
        IReadOnlyDictionary<Guid, bool> people,
        bool hasLocation)
    {
        /// <summary>No devices, scenes and people: every reference is missing, everything else is checked (a backup's definitions).</summary>
        public static Facts Empty { get; } = new(new Dictionary<Guid, EndpointFacts>(), new Dictionary<Guid, IReadOnlyList<SceneCommand>>(), new Dictionary<Guid, bool>(), true);

        /// <summary>Checks a scene that is being saved.</summary>
        public AutomationCheck CheckScene(IReadOnlyList<SceneCommand> commands, bool allowSafetyCritical) =>
            CheckScene(commands, _ => allowSafetyCritical);

        /// <summary>Checks a stored scene: the permission counts only for what was approved then.</summary>
        public AutomationCheck CheckScene(IReadOnlyList<SceneCommand> commands, IReadOnlyList<ApprovedCommand> approved) =>
            CheckScene(commands, asked => approved.Any(a => a.Covers(asked)));

        private AutomationCheck CheckScene(IReadOnlyList<SceneCommand> commands, Func<ApprovedCommand, bool> isAllowed)
        {
            ArgumentNullException.ThrowIfNull(commands);
            var check = new Findings();
            check.Size("commands", commands.Count, AutomationLimits.MaxActions);
            for (var i = 0; i < commands.Count; i++)
            {
                var path = At("commands", i);
                if (commands[i] is not { } command)
                {
                    check.Add(path, ErrorCodes.AutomationsRequired);
                    continue;
                }

                CheckCommand(check, path, command.EndpointId, command.CapabilityId, command.Command, command.Arguments);
            }

            return check.Finish(isAllowed);
        }

        /// <summary>Checks an automation that is being saved.</summary>
        public AutomationCheck CheckAutomation(AutomationDefinition definition, bool allowSafetyCritical) =>
            CheckAutomation(definition, _ => allowSafetyCritical);

        /// <summary>Checks a stored automation: the permission counts only for what was approved then.</summary>
        public AutomationCheck CheckAutomation(AutomationDefinition definition, IReadOnlyList<ApprovedCommand> approved) =>
            CheckAutomation(definition, asked => approved.Any(a => a.Covers(asked)));

        private AutomationCheck CheckAutomation(AutomationDefinition definition, Func<ApprovedCommand, bool> isAllowed)
        {
            ArgumentNullException.ThrowIfNull(definition);
            var check = new Findings();
            var triggers = definition.Triggers ?? [];
            check.Size("definition.triggers", triggers.Count, AutomationLimits.MaxTriggers);
            for (var i = 0; i < triggers.Count; i++)
            {
                CheckTrigger(check, At("definition.triggers", i), triggers[i]);
            }

            if (!Enum.IsDefined(definition.Mode))
            {
                check.Add("definition.mode", ErrorCodes.AutomationsInvalidValue);
            }

            if (definition.Condition is { } condition)
            {
                var count = 0;
                CheckCondition(check, "definition.condition", condition, 1, ref count);
                if (count > AutomationLimits.MaxConditions)
                {
                    check.Add("definition.condition", ErrorCodes.AutomationsTooMany);
                }
            }

            var actions = definition.Actions ?? [];
            check.Size("definition.actions", actions.Count, AutomationLimits.MaxActions);
            for (var i = 0; i < actions.Count; i++)
            {
                CheckAction(check, At("definition.actions", i), actions[i]);
            }

            for (var i = 0; i < triggers.Count; i++)
            {
                // Everybody who controls the home sets its mode, so a mode opens nothing.
                check.Require(
                    check.Critical.Count == 0 || triggers[i] is not ModeTrigger,
                    At("definition.triggers", i),
                    ErrorCodes.AutomationsModeNotSafetyCritical);

                // The household grows when somebody starts to share: the Admin approves for named people only.
                check.Require(
                    check.Critical.Count == 0 || triggers[i] is not PresenceTrigger { PersonId: null },
                    At("definition.triggers", i),
                    ErrorCodes.AutomationsPersonRequired);
            }

            if (check.Critical.Count > 0)
            {
                foreach (var part in SafeFlatten(definition.Condition))
                {
                    check.Require(part is not ModeCondition, "definition.condition", ErrorCodes.AutomationsModeNotSafetyCritical);
                    check.Require(part is not PresenceCondition { PersonId: null }, "definition.condition", ErrorCodes.AutomationsPersonRequired);
                }
            }

            return check.Finish(isAllowed);
        }

        private void CheckTrigger(Findings check, string path, AutomationTrigger? trigger)
        {
            switch (trigger)
            {
                case TimeTrigger time:
                    check.Require(LocalTime.TryParse(time.At, out _), $"{path}.at", ErrorCodes.AutomationsInvalidTime);
                    CheckWeekdays(check, path, time.Weekdays);
                    break;
                case SunTrigger sun:
                    check.Require(hasLocation, path, ErrorCodes.AutomationsLocationRequired);
                    check.Require(Enum.IsDefined(sun.Event), $"{path}.event", ErrorCodes.AutomationsInvalidValue);
                    check.Require(
                        sun.OffsetMinutes is >= -AutomationLimits.MaxSunOffsetMinutes and <= AutomationLimits.MaxSunOffsetMinutes,
                        $"{path}.offsetMinutes",
                        ErrorCodes.AutomationsInvalidValue);
                    CheckWeekdays(check, path, sun.Weekdays);
                    break;
                case StateTrigger state:
                    CheckWait(check, path, state.ForSeconds);
                    if (FindAttribute(check, path, state.Ref) is { } attribute)
                    {
                        CheckValue(check, $"{path}.from", attribute, state.From);
                        CheckValue(check, $"{path}.to", attribute, state.To);
                        if (attribute.Schema is MomentarySchema)
                        {
                            // An event is over at once: it has no value before it and cannot last.
                            check.Require(state.From is null, $"{path}.from", ErrorCodes.AutomationsInvalidValue);
                            check.Require(state.ForSeconds == 0, $"{path}.forSeconds", ErrorCodes.AutomationsInvalidValue);
                        }
                    }

                    break;
                case ThresholdTrigger threshold:
                    CheckWait(check, path, threshold.ForSeconds);
                    CheckNumber(check, path, threshold.Ref);
                    CheckRange(check, path, threshold.Above, threshold.Below);
                    break;
                case ModeTrigger mode:
                    check.Require(mode.To is null || Enum.IsDefined(mode.To.Value), $"{path}.to", ErrorCodes.AutomationsInvalidValue);
                    break;
                case PresenceTrigger presence:
                    check.Require(Enum.IsDefined(presence.Event), $"{path}.event", ErrorCodes.AutomationsInvalidValue);
                    CheckPerson(check, path, presence.PersonId);
                    break;
                default:
                    check.Add(path, ErrorCodes.AutomationsRequired);
                    break;
            }
        }

        /// <summary>Without a person it is about everybody who shares.</summary>
        private void CheckPerson(Findings check, string path, Guid? personId)
        {
            if (personId is { } id)
            {
                var known = people.TryGetValue(id, out var shares);
                check.Require(known, path, ErrorCodes.AutomationsReferenceMissing);
                check.Require(!known || shares, path, ErrorCodes.AutomationsPersonNotShared);
            }
        }

        private void CheckCondition(Findings check, string path, AutomationCondition? condition, int depth, ref int count)
        {
            count++;
            if (depth > AutomationLimits.MaxConditionDepth)
            {
                check.Add(path, ErrorCodes.AutomationsTooMany);
                return;
            }

            switch (condition)
            {
                case AllCondition all:
                    CheckGroup(check, path, all.Conditions, depth, ref count);
                    break;
                case AnyCondition any:
                    CheckGroup(check, path, any.Conditions, depth, ref count);
                    break;
                case NotCondition not:
                    CheckCondition(check, $"{path}.condition", not.Condition, depth + 1, ref count);
                    break;
                case StateCondition state:
                    if (FindAttribute(check, path, state.Ref) is { } attribute)
                    {
                        // Nothing "is" an event.
                        check.Require(
                            attribute.Schema is not MomentarySchema && state.Is is not null && state.Is.Kind != StateValueKind.Null,
                            $"{path}.is",
                            ErrorCodes.AutomationsInvalidValue);
                        CheckValue(check, $"{path}.is", attribute, state.Is);
                    }

                    break;
                case ThresholdCondition threshold:
                    CheckNumber(check, path, threshold.Ref);
                    CheckRange(check, path, threshold.Above, threshold.Below);
                    break;
                case TimeCondition time:
                    check.Require(
                        time.After is not null || time.Before is not null || time.Weekdays is { Count: > 0 },
                        path,
                        ErrorCodes.AutomationsRequired);
                    check.Require(time.After is null || LocalTime.TryParse(time.After, out _), $"{path}.after", ErrorCodes.AutomationsInvalidTime);
                    check.Require(time.Before is null || LocalTime.TryParse(time.Before, out _), $"{path}.before", ErrorCodes.AutomationsInvalidTime);
                    CheckWeekdays(check, path, time.Weekdays);
                    break;
                case ModeCondition mode:
                    check.Require(Enum.IsDefined(mode.Is), $"{path}.is", ErrorCodes.AutomationsInvalidValue);
                    break;
                case PresenceCondition presence:
                    check.Require(presence.Is is PresenceState.Home or PresenceState.Away, $"{path}.is", ErrorCodes.AutomationsInvalidValue);
                    CheckPerson(check, path, presence.PersonId);
                    break;
                default:
                    check.Add(path, ErrorCodes.AutomationsRequired);
                    break;
            }
        }

        private void CheckGroup(Findings check, string path, IReadOnlyList<AutomationCondition>? conditions, int depth, ref int count)
        {
            if (conditions is not { Count: > 0 })
            {
                check.Add(path, ErrorCodes.AutomationsRequired);
                return;
            }

            for (var i = 0; i < conditions.Count && count <= AutomationLimits.MaxConditions; i++)
            {
                CheckCondition(check, At($"{path}.conditions", i), conditions[i], depth + 1, ref count);
            }
        }

        private void CheckAction(Findings check, string path, AutomationAction? action)
        {
            switch (action)
            {
                case CommandAction command:
                    CheckCommand(check, path, command.EndpointId, command.CapabilityId, command.Command, command.Arguments);
                    break;
                case SceneAction scene:
                    if (!scenes.TryGetValue(scene.SceneId, out var commands))
                    {
                        check.Add(path, ErrorCodes.AutomationsReferenceMissing);
                        break;
                    }

                    // The scene shows its own problems; here only its safety counts.
                    foreach (var inner in commands.Where(c => IsGated(c.EndpointId, c.CapabilityId, c.Command)))
                    {
                        check.Critical.Add(Asked(inner.EndpointId, inner.CapabilityId, inner.Command, inner.Arguments));
                    }

                    break;
                case DelayAction delay:
                    check.Require(delay.Seconds is >= 1 and <= AutomationLimits.MaxDelaySeconds, $"{path}.seconds", ErrorCodes.AutomationsInvalidValue);
                    break;
                case ModeAction mode:
                    check.Require(Enum.IsDefined(mode.Mode), $"{path}.mode", ErrorCodes.AutomationsInvalidValue);
                    break;
                case NotifyAction notify:
                    check.Require(!string.IsNullOrWhiteSpace(notify.Message), $"{path}.message", ErrorCodes.AutomationsRequired);
                    check.Require(notify.Message is null or { Length: <= AutomationLimits.MessageMaxLength }, $"{path}.message", ErrorCodes.AutomationsTooMany);
                    break;
                default:
                    check.Add(path, ErrorCodes.AutomationsRequired);
                    break;
            }
        }

        private void CheckCommand(Findings check, string path, Guid endpointId, string? capabilityId, string? name, JsonElement? arguments)
        {
            if (Find(endpointId, capabilityId) is not { } capability || name is null || capability.Definition?.FindCommand(name) is not { } command)
            {
                check.Add(path, ErrorCodes.AutomationsReferenceMissing);
                return;
            }

            if (IsGated(command, endpoints[endpointId]))
            {
                check.Critical.Add(Asked(endpointId, capabilityId!, name, arguments));
            }

            // Without the current state: ranges that depend on a mode are checked again when the command is sent.
            var given = arguments is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } some ? some : _noArguments;
            foreach (var error in CommandValidator.Validate(command, given, capability.Constraints).Errors)
            {
                check.Add(
                    error.Argument is null ? $"{path}.arguments" : $"{path}.arguments.{error.Argument}",
                    CommandArgumentErrors.CodeFor(error.Kind));
            }
        }

        private ApprovedCommand Asked(Guid endpointId, string capabilityId, string name, JsonElement? arguments) =>
            new(endpointId, capabilityId, name, arguments, endpoints[endpointId].DeviceClass);

        private bool IsGated(Guid endpointId, string? capabilityId, string? name) =>
            name is not null
            && Find(endpointId, capabilityId)?.Definition?.FindCommand(name) is { } command
            && IsGated(command, endpoints[endpointId]);

        private static bool IsGated(CommandDefinition command, EndpointFacts endpoint) =>
            SafetyPolicy.IsGated(command, endpoint.DeviceClass, endpoint.RequiresPin);

        private CapabilityFacts? Find(Guid endpointId, string? capabilityId) =>
            capabilityId is not null && endpoints.TryGetValue(endpointId, out var endpoint) ? endpoint.Capabilities.GetValueOrDefault(capabilityId) : null;

        private AttributeDefinition? FindAttribute(Findings check, string path, AttributeRef attribute)
        {
            var found = attribute.Attribute is null ? null : Find(attribute.EndpointId, attribute.CapabilityId)?.Definition?.FindAttribute(attribute.Attribute);
            check.Require(found is not null, path, ErrorCodes.AutomationsReferenceMissing);
            check.Require(found is null || !endpoints[attribute.EndpointId].IsPersonDevice, path, ErrorCodes.AutomationsPersonDevice);
            return found;
        }

        private void CheckNumber(Findings check, string path, AttributeRef attribute)
        {
            if (FindAttribute(check, path, attribute) is { } found)
            {
                check.Require(found.Schema is NumberSchema, path, ErrorCodes.AutomationsInvalidValue);
            }
        }

        private static void CheckValue(Findings check, string path, AttributeDefinition attribute, StateValue? value) =>
            check.Require(
                value is null || (value.Kind != StateValueKind.Null && ValueSchemaValidator.Accepts(attribute.Schema, value)),
                path,
                ErrorCodes.AutomationsInvalidValue);

        private static void CheckRange(Findings check, string path, double? above, double? below)
        {
            check.Require(above is not null || below is not null, path, ErrorCodes.AutomationsRequired);
            check.Require(above is null || below is null || above < below, $"{path}.below", ErrorCodes.AutomationsInvalidValue);
        }

        private static void CheckWait(Findings check, string path, int seconds) =>
            check.Require(seconds is >= 0 and <= AutomationLimits.MaxForSeconds, $"{path}.forSeconds", ErrorCodes.AutomationsInvalidValue);

        private static void CheckWeekdays(Findings check, string path, IReadOnlyList<Weekday>? weekdays) =>
            check.Require(weekdays is null || weekdays.All(Enum.IsDefined), $"{path}.weekdays", ErrorCodes.AutomationsInvalidValue);

        private static string At(string list, int index) => string.Create(CultureInfo.InvariantCulture, $"{list}[{index}]");
    }

    private sealed class Findings
    {
        private readonly List<AutomationProblemDto> _problems = [];

        public List<ApprovedCommand> Critical { get; } = [];

        public void Add(string path, string code) => _problems.Add(new AutomationProblemDto(path, code));

        public void Require(bool condition, string path, string code)
        {
            if (!condition)
            {
                Add(path, code);
            }
        }

        public void Size(string path, int count, int max)
        {
            Require(count > 0, path, ErrorCodes.AutomationsRequired);
            Require(count <= max, path, ErrorCodes.AutomationsTooMany);
        }

        public AutomationCheck Finish(Func<ApprovedCommand, bool> isAllowed)
        {
            var allowed = Critical.All(isAllowed);
            Require(allowed, "allowSafetyCritical", ErrorCodes.AutomationsSafetyPermissionRequired);
            return new AutomationCheck(_problems, Critical, allowed);
        }
    }
}
