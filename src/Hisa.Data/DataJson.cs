using System.Text.Json.Serialization;

namespace Hisa.Data;

/// <summary>
/// What identifies a repeated room message. Its JSON is hashed into keys already stored in the database, so the
/// property names and their order must not change.
/// </summary>
internal sealed record XmppMessageFingerprint(string Sender, string Body, long Stamp);

/// <summary>Compiler-generated JSON for this project; see <see cref="Hisa.Core.Json.CoreJson"/>.</summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(XmppMessageFingerprint))]
internal sealed partial class DataJson : JsonSerializerContext
{
}
