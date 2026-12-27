namespace ControlHome.Domain.Automations;

/// <summary>Walks a definition's parts and moves its endpoint references (a device was replaced by another).</summary>
public static class AutomationReferences
{
    /// <summary>The condition and everything below it.</summary>
    public static IEnumerable<AutomationCondition> Flatten(AutomationCondition? condition)
    {
        if (condition is null)
        {
            yield break;
        }

        yield return condition;
        var children = condition switch
        {
            AllCondition all => all.Conditions,
            AnyCondition any => any.Conditions,
            NotCondition not => [not.Condition],
            _ => [],
        };
        foreach (var inner in children.SelectMany(Flatten))
        {
            yield return inner;
        }
    }

    /// <summary>The definition with every endpoint in <paramref name="endpoints"/> replaced by its new one.</summary>
    public static AutomationDefinition Remap(AutomationDefinition definition, IReadOnlyDictionary<Guid, Guid> endpoints)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(endpoints);
        return definition with
        {
            Triggers =
            [
                .. definition.Triggers.Select(t => t switch
                {
                    StateTrigger state => state with { EndpointId = Map(state.EndpointId) },
                    ThresholdTrigger threshold => threshold with { EndpointId = Map(threshold.EndpointId) },
                    _ => t,
                }),
            ],
            Condition = definition.Condition is null ? null : RemapCondition(definition.Condition),
            Actions = [.. definition.Actions.Select(a => a is CommandAction command ? command with { EndpointId = Map(command.EndpointId) } : a)],
        };

        Guid Map(Guid id) => endpoints.GetValueOrDefault(id, id);

        AutomationCondition RemapCondition(AutomationCondition condition) => condition switch
        {
            AllCondition all => new AllCondition([.. all.Conditions.Select(RemapCondition)]),
            AnyCondition any => new AnyCondition([.. any.Conditions.Select(RemapCondition)]),
            NotCondition not => new NotCondition(RemapCondition(not.Condition)),
            StateCondition state => state with { EndpointId = Map(state.EndpointId) },
            ThresholdCondition threshold => threshold with { EndpointId = Map(threshold.EndpointId) },
            _ => condition,
        };
    }

    public static IReadOnlyList<SceneCommand> Remap(IReadOnlyList<SceneCommand> commands, IReadOnlyDictionary<Guid, Guid> endpoints)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(endpoints);
        return [.. commands.Select(c => c with { EndpointId = endpoints.GetValueOrDefault(c.EndpointId, c.EndpointId) })];
    }
}
