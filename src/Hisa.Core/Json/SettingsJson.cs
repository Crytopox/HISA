using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Hisa.Core.Json;

/// <summary>JSON options for saved settings, whose types live in several projects.</summary>
public static class SettingsJson
{
    /// <param name="resolvers">The contexts of the other projects; <see cref="CoreJson"/> is always included.</param>
    public static JsonSerializerOptions CreateOptions(IEnumerable<IJsonTypeInfoResolver>? resolvers = null)
    {
        var chain = new List<IJsonTypeInfoResolver> { CoreJson.Default };
        if (resolvers is not null) chain.AddRange(resolvers);
        // Builds that still have reflection can also store a type nobody listed.
        if (JsonSerializer.IsReflectionEnabledByDefault) chain.Add(ReflectionResolver());
        return new JsonSerializerOptions { TypeInfoResolver = JsonTypeInfoResolver.Combine([.. chain]) };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only reached when reflection-based JSON is enabled.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only reached when reflection-based JSON is enabled.")]
    private static IJsonTypeInfoResolver ReflectionResolver() => new DefaultJsonTypeInfoResolver();

    public static JsonTypeInfo<T> TypeInfo<T>(JsonSerializerOptions options) => (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
}
