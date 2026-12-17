using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using O2Html.Converters;
using O2Html.Dom;
using O2Html.Dom.Elements;

namespace O2Html;

/// <summary>
/// Provides methods for converting .NET objects or value types to HTML.
/// </summary>
public sealed class HtmlSerializer
{

    // Using a weak table because a strong static reference to a Type from a collectible load context, like a
    // user script's types, would keep that context, and every assembly in it, loaded.
    private static readonly ConditionalWeakTable<Type, CachedTypeInfo> _typeInfoCache = new();

    // Per instance, because each serializer has its own converters.
    private readonly ConcurrentDictionary<Type, HtmlConverter?> _converterCache = new();

    // Per instance, because each serializer has its own options. A serializer is made for one serialization, so
    // what it looked up stays as it was for the whole of it. Made when first needed, as most serializers replace nothing.
    private ConcurrentDictionary<Type, Func<object, object?>?>? _replacementCache;
    private Func<Type, Func<object, object?>?>? _getReplacement;

    /// <summary>
    /// The most times a value is replaced in a row, see <see cref="HtmlSerializerOptions.ValueReplacement"/>.
    /// </summary>
    public const int MaxReplacements = 8;

    private static readonly HashSet<Type> _numericTypes = new()
    {
        typeof(byte), typeof(sbyte),
        typeof(short), typeof(ushort),
        typeof(int), typeof(uint),
        typeof(long), typeof(ulong),
        typeof(float), typeof(double), typeof(decimal),
        typeof(IntPtr), typeof(UIntPtr),
    };

    private static readonly HashSet<Type> _temporalTypes = new()
    {
        typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan),
#if NET6_0_OR_GREATER
        typeof(DateOnly), typeof(TimeOnly),
#endif
    };

    // First converter in list that can convert type will be selected.
    private static readonly HtmlConverter[] _defaultHtmlConverters = new HtmlConverter[]
    {
        new FileSystemInfoHtmlConverter(),
        new TwoDimensionalArrayHtmlConverter(),
        new DataSetHtmlConverter(),
        new DataTableHtmlConverter(),
#if NETCOREAPP3_0_OR_GREATER
        new JsonDocumentHtmlConverter(),
#endif
        new XNodeHtmlConverter(),
        new XmlNodeHtmlConverter(),
        new DotNetTypeWithStringRepresentationHtmlConverter(),
#if NETSTANDARD2_1 || NETCOREAPP3_0_OR_GREATER
        new TupleHtmlConverter(),
#endif
#if NETSTANDARD2_1 || NETCOREAPP2_1_OR_GREATER
        new MemoryHtmlConverter(),
#endif
        new CollectionHtmlConverter(),
        new ObjectHtmlConverter(),
    };

    public HtmlSerializer(HtmlSerializerOptions? serializerSettings = null)
    {
        SerializerOptions = serializerSettings ?? new HtmlSerializerOptions();

        // First converter in list that can convert type will be selected.
        Converters = new List<HtmlConverter>();

        // Insert user-defined converters at the beginning so they take precedence.
        Converters.AddRange(SerializerOptions.Converters);

        // Add default converters after user-defined ones.
        Converters.AddRange(_defaultHtmlConverters);
    }

    public HtmlSerializerOptions SerializerOptions { get; }

    public List<HtmlConverter> Converters { get; }

    /// <summary>
    /// Called when the object being serialized is a collection, once its table has its headers and before
    /// its first item is read. Lets the caller follow the rows as they are added. It is not called for
    /// collections nested within the object being serialized.
    /// </summary>
    public Action<CollectionProgress>? RootCollectionStarted { get; set; }


    /// <summary>
    /// Serializes an object to a HTML DOM object tree.
    /// </summary>
    /// <param name="obj">The object or value type to serialize.</param>
    /// <param name="htmlSerializerSettings">Serialization settings.</param>
    /// <typeparam name="T">Type of object being serialized.</typeparam>
    /// <returns>HTML DOM object tree representing the object or value type being serialized.</returns>
    public static Node Serialize<T>(T? obj, HtmlSerializerOptions? htmlSerializerSettings = null)
    {
        var serializer = Create(htmlSerializerSettings);

        var type = typeof(T);

        if (obj != null && type == typeof(object))
        {
            type = obj.GetType();
        }

        return serializer.Serialize(obj, type);
    }

    public Node Serialize<T>(T? obj, Type type, SerializationScope? serializationScope = null)
    {
        if (obj == null)
        {
            return new Null(SerializerOptions.CssClasses.Null);
        }

        serializationScope = GetSerializationScope(serializationScope);

        // Nothing is shown this deep, not even text, which is shown one level deeper than anything else. So there is
        // no need to know what a value would be replaced with.
        if (serializationScope.Depth > SerializerOptions.MaxDepth + 1)
        {
            return new MaxDepthReached(SerializerOptions.CssClasses.MaxDepthReached);
        }

        if (TryReplace(obj, out var replacement, out var failure))
        {
            return SerializeReplacement(obj, replacement, failure, serializationScope);
        }

        if (ShouldShortCircuit(obj, type, type, checkReferenceLoop: true, serializationScope, SerializerOptions, out var shortCircuitValue))
        {
            return shortCircuitValue!;
        }

        return GetConverterOrThrow(type).WriteHtml(obj, type, serializationScope, this);
    }

    /// <summary>
    /// Serializes what a value is replaced with, see <see cref="TryReplace(object, Func{Type, Func{object, object}}, out object, out Exception)"/>.
    /// </summary>
    /// <param name="obj">The value that was replaced.</param>
    /// <param name="replacement">What it was replaced with.</param>
    /// <param name="failure">Why replacing it failed, if it did.</param>
    /// <param name="serializationScope">The scope of <paramref name="obj"/>.</param>
    private Node SerializeReplacement(object obj, object? replacement, Exception? failure, SerializationScope serializationScope)
    {
        if (failure != null)
        {
            return new ValueReplacementFailed(obj.GetType(), failure, SerializerOptions.CssClasses.ValueReplacementFailed);
        }

        if (replacement == null)
        {
            return new Null(SerializerOptions.CssClasses.Null);
        }

        // HTML is shown as it is, as it is when it is dumped itself.
        if (replacement is Node node)
        {
            return node;
        }

        var replacementType = replacement.GetType();

        // Text cannot lead back to anything, so text that a value is replaced with is shown even if the value
        // itself is already being serialized. Anything else could lead back to the value, so the check for a
        // reference loop is made on the value: what it is replaced with may well be new every time.
        var replacementIsText = GetTypeCategory(replacementType) == TypeCategory.DotNetTypeWithStringRepresentation;

        if (ShouldShortCircuit(
                obj,
                obj.GetType(),
                replacementType,
                checkReferenceLoop: !replacementIsText,
                serializationScope,
                SerializerOptions,
                out var shortCircuitValue))
        {
            return shortCircuitValue!;
        }

        return GetConverterOrThrow(replacementType).WriteHtml(replacement, replacementType, serializationScope, this);
    }

    public void SerializeWithinTableRow<T>(TableRow tr, T? obj, Type type, SerializationScope? serializationScope = null)
    {
        if (obj == null)
        {
            this.AddAndGetValueCell(tr, obj)
                .AddAndGetNull().AddClass(SerializerOptions.CssClasses.Null);

            return;
        }

        serializationScope = GetSerializationScope(serializationScope);

        if (serializationScope.Depth > SerializerOptions.MaxDepth)
        {
            return;
        }

        if (TryReplace(obj, out var replacement, out var failure))
        {
            // What a value is replaced with is not laid out in the columns of the value's type: it goes in a
            // single cell.
            this.AddAndGetValueCell(tr, replacement)
                .SetTitle(obj.GetType().GetReadableName(true))
                .AddChild(SerializeReplacement(obj, replacement, failure, serializationScope));

            return;
        }

        GetConverterOrThrow(type).WriteHtmlWithinTableRow(tr, obj, type, serializationScope, this);
    }

    /// <summary>
    /// Whether values of a type are replaced with something else before they are serialized, as
    /// <see cref="HtmlSerializerOptions.ValueReplacement"/> says.
    /// </summary>
    public bool HasReplacement(Type type)
    {
        return GetReplacement(type) != null;
    }

    /// <summary>
    /// Gets what a value is shown as, as <see cref="HtmlSerializerOptions.ValueReplacement"/> says: the value itself
    /// if it is not replaced, or if replacing it fails.
    /// </summary>
    public object? GetReplacementOrSelf(object value)
    {
        return TryReplace(value, out var replacement, out var failure) && failure == null ? replacement : value;
    }

    private Func<object, object?>? GetReplacement(Type type)
    {
        var getReplacement = SerializerOptions.ValueReplacement;

        return getReplacement == null
            ? null
            : LazyInitializer.EnsureInitialized(ref _replacementCache, () => new(concurrencyLevel: 1, capacity: 4))!
                .GetOrAdd(type, getReplacement);
    }

    /// <summary>
    /// Replaces a value as <see cref="HtmlSerializerOptions.ValueReplacement"/> says.
    /// </summary>
    private bool TryReplace(object value, out object? replacement, out Exception? failure)
    {
        if (SerializerOptions.ValueReplacement == null)
        {
            replacement = value;
            failure = null;
            return false;
        }

        return TryReplace(value, _getReplacement ??= GetReplacement, out replacement, out failure);
    }

    /// <summary>
    /// Replaces a value with what <paramref name="getReplacement"/> gives for its type. A replacement is itself
    /// replaced if its type is, up to <see cref="MaxReplacements"/> times, except when it is of the same type as what
    /// it replaced: that would never end.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="getReplacement">
    /// Gets what to replace values of a type with, or null to keep them. Must not throw.
    /// </param>
    /// <param name="replacement">What the value is replaced with: the value itself if it is not replaced.</param>
    /// <param name="failure">What replacing the value threw, if it did.</param>
    /// <returns>
    /// True if the value is shown as something other than itself, or replacing it failed. <paramref name="failure"/>
    /// is then set if replacing it failed.
    /// </returns>
    public static bool TryReplace(
        object value,
        Func<Type, Func<object, object?>?> getReplacement,
        out object? replacement,
        out Exception? failure)
    {
        replacement = value;
        failure = null;

        for (var i = 0; i < MaxReplacements && replacement != null; i++)
        {
            var currentType = replacement.GetType();
            var replace = getReplacement(currentType);

            if (replace == null)
            {
                break;
            }

            try
            {
                replacement = replace(replacement);
            }
            catch (Exception ex)
            {
                replacement = null;
                failure = ex;
                return true;
            }

            if (replacement != null && replacement.GetType() == currentType)
            {
                break;
            }
        }

        return !ReferenceEquals(replacement, value);
    }

    private HtmlConverter GetConverterOrThrow(Type type)
    {
        return GetConverter(type)
               ?? throw new HtmlSerializationException($"Could not find a {nameof(HtmlConverter)} for type: {type}");
    }

    internal static TypeCategory GetTypeCategory(Type type)
    {
        var cached = _typeInfoCache.GetOrCreateValue(type);
        if (cached.TryGetTypeCategory(out var category))
            return category;

        if (IsDotNetTypeWithStringRepresentation(type))
        {
            category = TypeCategory.DotNetTypeWithStringRepresentation;
        }
        else if (IsCollectionType(type))
        {
            category = TypeCategory.Collection;
        }
        else
        {
            category = TypeCategory.SingleObject;
        }

        cached.SetTypeCategory(category);
        return category;
    }

    internal static ValueKind GetValueKind(Type type)
    {
        var cached = _typeInfoCache.GetOrCreateValue(type);
        if (cached.TryGetValueKind(out var kind))
        {
            return kind;
        }

        var valueType = Nullable.GetUnderlyingType(type) ?? type;

        if (valueType.IsEnum)
        {
            kind = ValueKind.Enum;
        }
        else if (valueType == typeof(bool))
        {
            kind = ValueKind.Boolean;
        }
        else if (_numericTypes.Contains(valueType))
        {
            kind = ValueKind.Numeric;
        }
        else if (_temporalTypes.Contains(valueType))
        {
            kind = ValueKind.Temporal;
        }
        else
        {
            kind = ValueKind.Text;
        }

        cached.SetValueKind(kind);
        return kind;
    }

    internal HtmlConverter? GetConverter(Type type)
    {
        if (_converterCache.TryGetValue(type, out var match))
            return match;

        foreach (var converter in Converters)
        {
            if (!converter.CanConvert(type)) continue;
            _converterCache.TryAdd(type, converter);
            return converter;
        }

        _converterCache.TryAdd(type, null);
        return null;
    }

    private SerializationScope GetSerializationScope(SerializationScope? serializationScope)
    {
        return serializationScope == null
            ? new SerializationScope(0)
            : new SerializationScope(serializationScope.Depth + 1, serializationScope);
    }


    /// <param name="obj">The value being serialized.</param>
    /// <param name="type">The type <paramref name="obj"/> is serialized as.</param>
    /// <param name="shownType">The type of what is shown for <paramref name="obj"/>, which decides how deep it can be shown.</param>
    /// <param name="checkReferenceLoop">Whether to check if <paramref name="obj"/> is already being serialized.</param>
    /// <param name="serializationScope">The scope <paramref name="obj"/> is serialized in.</param>
    /// <param name="htmlSerializerOptions">The serializer's options.</param>
    /// <param name="shortCircuitValue">What to show in place of <paramref name="obj"/>, if it is not serialized.</param>
    private static bool ShouldShortCircuit<T>(
        T obj,
        Type type,
        Type shownType,
        bool checkReferenceLoop,
        SerializationScope serializationScope,
        HtmlSerializerOptions htmlSerializerOptions,
#if NETSTANDARD2_1 || NETCOREAPP3_0_OR_GREATER
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)]
#endif
        out Node? shortCircuitValue)
    {
        shortCircuitValue = null;

        // Check #1: Check Max Depth
        var isSimpleType = GetTypeCategory(shownType) == TypeCategory.DotNetTypeWithStringRepresentation;

        // Values with string representations are serialized one level deeper, which the callers check for.
        if (!isSimpleType && serializationScope.Depth > htmlSerializerOptions.MaxDepth)
        {
            shortCircuitValue = new MaxDepthReached(htmlSerializerOptions.CssClasses.MaxDepthReached);
            return true;
        }

        // Check #2: Check if we have a reference loop
        if (!checkReferenceLoop || !serializationScope.CheckAlreadySerializedOrAdd(obj))
        {
            return false;
        }

        var referenceLoopHandling = htmlSerializerOptions.ReferenceLoopHandling;

        if (referenceLoopHandling == ReferenceLoopHandling.IgnoreAndSerializeCyclicReference)
        {
            shortCircuitValue = new CyclicReference(type).AddClass(htmlSerializerOptions.CssClasses.CyclicReference);
        }
        else if (referenceLoopHandling == ReferenceLoopHandling.Ignore)
        {
            shortCircuitValue = new Element("div");
        }
        else if (referenceLoopHandling == ReferenceLoopHandling.Error)
        {
            throw new HtmlSerializationException($"A reference loop was detected. Object already serialized: {type.FullName}");
        }

        return shortCircuitValue != null;
    }

    internal static PropertyInfo[] GetReadableProperties(Type type)
    {
        var cached = _typeInfoCache.GetOrCreateValue(type);
        var propertyInfos = cached.ReadableProperties;
        if (propertyInfos != null)
            return propertyInfos;

        propertyInfos = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            // Only include readable properties, and exclude indexer properties
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
            // Exclude properties that exist in base types and are hidden by properties in derived types
            .GroupBy(p => p.Name)
            .Select(g => g.OrderBy(p => p.DeclaringType == type).First())
            .ToArray();

        cached.ReadableProperties = propertyInfos;
        return propertyInfos;
    }

    public static Type? GetCollectionElementType(Type collectionType)
    {
        var cached = _typeInfoCache.GetOrCreateValue(collectionType);
        var elementTypeBox = cached.CollectionElementType;
        if (elementTypeBox != null)
            return elementTypeBox.Value;

        var elementType = collectionType.GetCollectionElementType();

        cached.CollectionElementType = new StrongBox<Type?>(elementType);

        return elementType;
    }

    public static bool IsDotNetTypeWithStringRepresentation(Type type)
    {
        return type.IsPrimitive
               || type.IsEnum
               || type == typeof(string)
               || typeof(IFormattable).IsAssignableFrom(type)
               || typeof(Exception).IsAssignableFrom(type)
               || typeof(Type).IsAssignableFrom(type)
               || Nullable.GetUnderlyingType(type) != null
               || typeof(XNode).IsAssignableFrom(type)
               || typeof(XmlNode).IsAssignableFrom(type)
            ;
    }

    public static bool IsObjectType(Type type)
    {
        return !IsDotNetTypeWithStringRepresentation(type) && !IsCollectionType(type);
    }

    public static bool IsCollectionType(Type type)
    {
        return type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type);
    }

    public static HtmlSerializer Create(HtmlSerializerOptions? serializerSettings = null)
    {
        return new HtmlSerializer(serializerSettings);
    }
}
