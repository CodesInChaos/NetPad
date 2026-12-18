using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace NetPad.Presentation;

/// <summary>
/// What values of a type are dumped as, in place of themselves: what a rule registered by the script returns, or
/// else what the type's own <c>ToDump()</c> method returns.
/// </summary>
internal static class DumpRules
{
    private const string ToDumpMethodName = "ToDump";

    private static readonly object _lock = new();
    private static Rules _rules = Rules.None;
    private static long _changes;

    // Weak, because a strong static reference to a Type from a collectible load context, like a user script's
    // types, would keep that context, and every assembly in it, loaded.
    private static readonly ConditionalWeakTable<Type, ToDumpMethod> _toDumpMethods = new();

    /// <summary>
    /// Values of type <typeparamref name="T"/>, and of types derived from it, are dumped as what
    /// <paramref name="toDump"/> returns. Replaces the rule registered for <typeparamref name="T"/> before, if any.
    /// </summary>
    public static void Register<T>(Func<T, object?> toDump)
    {
        ArgumentNullException.ThrowIfNull(toDump);

        // A value of a nullable type is boxed as a value of its underlying type, which is what it is looked up by.
        var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);

        lock (_lock)
        {
            var change = ++_changes;
            _rules = new Rules(_rules.ByType.SetItem(type, new Rule(value => toDump((T)value), change)), change);
        }
    }

    /// <summary>
    /// Removes the rules registered by the script. Rules hold the script's delegates and types, so they must not
    /// outlive the run that registered them.
    /// </summary>
    public static void Reset()
    {
        lock (_lock)
        {
            if (!_rules.ByType.IsEmpty)
            {
                _rules = new Rules(ImmutableDictionary<Type, Rule>.Empty, ++_changes);
            }
        }
    }

    /// <summary>
    /// Changes whenever the registered rules change.
    /// </summary>
    public static long Version => Volatile.Read(ref _rules).Version;

    /// <summary>
    /// Gets what to dump values of a type as, or null to dump them as they are.
    /// </summary>
    /// <param name="type">
    /// The type of a value. A nullable type stands for its underlying type, as values are never boxed as nullable.
    /// </param>
    /// <returns>
    /// In order: the rule registered for <paramref name="type"/>, for its nearest base class, or for an interface it
    /// implements (the one registered last if there are several); or else the type's own <c>ToDump()</c> method. If
    /// looking for that method throws, what it threw is thrown in place of what values are dumped as.
    /// </returns>
    public static Func<object, object?>? GetReplacement(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        var rules = Volatile.Read(ref _rules);

        if (rules.ByType.IsEmpty)
        {
            return GetToDumpMethod(type);
        }

        return rules.Found.GetOrAdd(type, static (t, r) => FindRule(r.ByType, t)?.ToDump ?? GetToDumpMethod(t), rules);
    }

    private static Func<object, object?>? GetToDumpMethod(Type type) => _toDumpMethods.GetValue(type, FindToDumpMethod).Invoke;

    private static Rule? FindRule(ImmutableDictionary<Type, Rule> rules, Type type)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            if (rules.TryGetValue(current, out var rule))
            {
                return rule;
            }
        }

        Rule? latest = null;

        foreach (var implemented in type.GetInterfaces())
        {
            if (rules.TryGetValue(implemented, out var rule) && (latest == null || rule.Registration > latest.Registration))
            {
                latest = rule;
            }
        }

        return latest;
    }

    /// <summary>
    /// Finds an instance method named <c>ToDump</c> with no parameters that returns something, of any accessibility,
    /// declared on the type or inherited. It is found by name so that a type does not need to reference NetPad to
    /// have one, and the same method works in LINQPad.
    /// </summary>
    private static ToDumpMethod FindToDumpMethod(Type type)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        try
        {
            // The hierarchy is walked by hand, as a base class's private method is not found through a derived type.
            for (var current = type; current != null && current != typeof(object); current = current.BaseType)
            {
                var method = current.GetMethod(ToDumpMethodName, flags, binder: null, Type.EmptyTypes, modifiers: null);

                if (method != null && method.ReturnType != typeof(void) && !method.ContainsGenericParameters)
                {
                    // What the method throws is what is shown, not the exception that reflection wraps it in.
                    return new ToDumpMethod(value =>
                        method.Invoke(value, BindingFlags.DoNotWrapExceptions, binder: null, parameters: null, culture: null));
                }
            }
        }
        catch (Exception ex)
        {
            // Shown in place of each value of the type, instead of failing the whole dump.
            return new ToDumpMethod(_ => throw ex);
        }

        return ToDumpMethod.None;
    }

    private sealed record Rule(Func<object, object?> ToDump, long Registration);

    /// <summary>
    /// The registered rules, and what was found for each type looked up while they were the ones registered. Both
    /// are replaced together, so neither keeps the script's types once the rules are removed.
    /// </summary>
    private sealed class Rules(ImmutableDictionary<Type, Rule> byType, long version)
    {
        public static readonly Rules None = new(ImmutableDictionary<Type, Rule>.Empty, 0);

        public ImmutableDictionary<Type, Rule> ByType { get; } = byType;
        public long Version { get; } = version;
        public ConcurrentDictionary<Type, Func<object, object?>?> Found { get; } = new();
    }

    private sealed record ToDumpMethod(Func<object, object?>? Invoke)
    {
        public static readonly ToDumpMethod None = new((Func<object, object?>?)null);
    }
}
