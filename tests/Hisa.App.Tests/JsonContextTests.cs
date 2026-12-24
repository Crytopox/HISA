using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Hisa.Core.Abstractions;
using Hisa.Core.Json;
using Hisa.Data.Database;
using Hisa.Rendering.Controls;
using Hisa.Services.Background;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hisa.App.Tests;

/// <summary>
/// Native AOT builds only have compiler-generated JSON. These tests find types missing from it, and check that it reads
/// and writes exactly what reflection-based JSON does, so data saved by other builds keeps loading.
/// </summary>
public sealed class JsonContextTests
{
    private static readonly Assembly[] Assemblies =
        [typeof(App).Assembly, typeof(CoreJson).Assembly, typeof(SqliteSettingsService).Assembly, typeof(Hisa.Esi.ServiceCollectionExtensions).Assembly,
            typeof(MapControl).Assembly, typeof(Hisa.Services.MapDataService).Assembly, Assembly.Load("Hisa.Logs")];

    /// <summary>What the settings service uses in an AOT build: only what is registered, no reflection.</summary>
    private static JsonSerializerOptions RegisteredOptions()
    {
        var services = new ServiceCollection();
        services.AddHisaServices(new ConfigurationBuilder().Build());
        var resolvers = services.Where(s => s.ServiceType == typeof(IJsonTypeInfoResolver)).Select(s => (IJsonTypeInfoResolver)s.ImplementationInstance!);
        return new JsonSerializerOptions { TypeInfoResolver = JsonTypeInfoResolver.Combine([CoreJson.Default, AppJson.Default, .. resolvers]) };
    }

    private static IEnumerable<MethodInfo> GenericCalls()
    {
        foreach (var module in Assemblies.Select(a => a.ManifestModule))
        {
            int rows;
            unsafe
            {
                Assert.True(module.Assembly.TryGetRawMetadata(out var blob, out var length));
                rows = new MetadataReader(blob, length).GetTableRowCount(TableIndex.MethodSpec);
            }

            for (var row = 1; row <= rows; row++)
            {
                MethodBase? method;
                try { method = module.ResolveMethod(0x2B000000 | row); }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException) { continue; } // Uses the type parameters of its caller.
                if (method is MethodInfo info) yield return info;
            }
        }
    }

    [Fact]
    public void EverySettingsTypeIsListed()
    {
        var options = RegisteredOptions();
        var types = GenericCalls().Where(m => m.DeclaringType == typeof(ISettingsService))
            .Select(m => m.GetGenericArguments()[0]).Where(t => !t.ContainsGenericParameters).ToHashSet();
        Assert.True(types.Count > 50, $"Only {types.Count} settings types found; the scan is broken.");
        Assert.Empty(types.Where(t => !options.TryGetTypeInfo(t, out _)).Select(t => t.ToString()));
    }

    [Fact]
    public void NoCallUsesReflectionBasedJson() =>
        Assert.Empty(GenericCalls()
            .Where(m => m.DeclaringType?.Namespace is { } ns && (ns.StartsWith("System.Text.Json") || ns == "System.Net.Http.Json"))
            .Where(m => m.IsDefined(typeof(RequiresUnreferencedCodeAttribute))).Select(m => m.ToString()));

    public static TheoryData<string> Contexts() => new(ContextTypes().Select(t => t.FullName!));

    private static IEnumerable<Type> ContextTypes() =>
        Assemblies.SelectMany(a => a.GetTypes()).Where(t => t.IsSubclassOf(typeof(JsonSerializerContext)));

    [Theory]
    [MemberData(nameof(Contexts))]
    public void GeneratedJsonMatchesReflection(string contextName)
    {
        var contextType = ContextTypes().Single(t => t.FullName == contextName);
        var problems = new SortedSet<string>();
        foreach (var defaults in new[] { JsonSerializerDefaults.General, JsonSerializerDefaults.Web })
        {
            var generated = new JsonSerializerOptions(defaults);
            generated.TypeInfoResolver = (IJsonTypeInfoResolver)Activator.CreateInstance(contextType)!;
            var reflection = new JsonSerializerOptions(defaults) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
            var listed = contextType.GetCustomAttributesData().Where(a => a.AttributeType == typeof(JsonSerializableAttribute))
                .Select(a => (Type)a.ConstructorArguments[0].Value!);
            var types = new HashSet<Type>();
            foreach (var type in listed) Collect(type, reflection, types);
            Assert.NotEmpty(types);

            foreach (var type in types)
            {
                Compare(type, Sample(type, reflection, full: true, 0), "full");
                // What an older version saved: only the properties that must be there.
                Compare(type, Sample(type, reflection, full: false, 0), "missing properties");
            }

            void Compare(Type type, JsonNode? sample, string what)
            {
                var json = sample?.ToJsonString() ?? "null";
                var expected = RoundTrip(json, type, reflection);
                var actual = RoundTrip(json, type, generated);
                if (expected != actual) problems.Add($"{type} ({what}):\n  reflection {expected}\n  generated  {actual}");
                if (what == "full" && expected.StartsWith('!')) problems.Add($"{type}: the sample {json} does not load: {expected}");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private static string RoundTrip(string json, Type type, JsonSerializerOptions options)
    {
        try { return JsonSerializer.Serialize(JsonSerializer.Deserialize(json, type, options), type, options); }
        catch (Exception ex) { return "!" + ex.GetType().Name; }
    }

    private static void Collect(Type type, JsonSerializerOptions options, HashSet<Type> found)
    {
        var info = options.GetTypeInfo(type);
        if (!found.Add(type)) return;
        if (info.ElementType is { } element) Collect(element, options, found);
        if (info.KeyType is { } key) Collect(key, options, found);
        if (Nullable.GetUnderlyingType(type) is { } underlying) Collect(underlying, options, found);
        foreach (var property in info.Properties.Where(p => p.Get is not null || p.Set is not null)) Collect(property.PropertyType, options, found);
    }

    private static JsonNode? Sample(Type type, JsonSerializerOptions options, bool full, int depth)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return "text";
        if (type == typeof(bool)) return true;
        if (type == typeof(byte[])) return "AQID";
        if (type == typeof(Guid)) return "6f9619ff-8b86-d011-b42d-00c04fc964ff";
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) return "2026-12-24T10:20:30Z";
        if (type == typeof(TimeSpan)) return "01:02:03";
        if (type.IsEnum) return JsonValue.Create(Convert.ToInt64(Enum.GetValuesAsUnderlyingType(type).Cast<object>().Last()));
        if (type.IsPrimitive || type == typeof(decimal)) return 7;

        var info = options.GetTypeInfo(type);
        switch (info.Kind)
        {
            case JsonTypeInfoKind.Enumerable:
                return depth > 6 ? new JsonArray() : new JsonArray(Sample(info.ElementType!, options, full, depth + 1));
            case JsonTypeInfoKind.Dictionary:
                var key = info.KeyType == typeof(string) ? "key" : info.KeyType!.IsEnum ? Enum.GetNames(info.KeyType).Last() : "7";
                return new JsonObject { [key] = Sample(info.ElementType!, options, full, depth + 1) };
            case JsonTypeInfoKind.Object:
                var result = new JsonObject();
                foreach (var property in info.Properties.Where(p => full ? p.Set is not null || p.AssociatedParameter is not null : p.IsRequired))
                    result[property.Name] = depth > 6 ? null : Sample(property.PropertyType, options, full, depth + 1);
                return result;
            default:
                return 7;
        }
    }
}
