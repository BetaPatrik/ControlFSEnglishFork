using System.Globalization;
using System.Text;
using System.Text.Json;
using ControlFS.Core.Actions;

namespace ControlFS.Core.Input.Mapping;

/// <summary>Perfil de controle rejeitado (arquivo importado ou salvo). A mensagem é para o usuário.</summary>
public sealed class ControllerProfileException : Exception
{
    public ControllerProfileException() : base("Invalid controller profile.")
    {
    }

    public ControllerProfileException(string message) : base(message)
    {
    }

    public ControllerProfileException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>
/// Formato JSON versionado dos perfis de controle. É uma fronteira de segurança (perfis podem vir de outra pessoa):
/// tamanho e profundidade limitados, somente as propriedades conhecidas (nada de campos extras, caminhos ou comandos),
/// tipos e faixas conferidos, controles obrigatórios presentes e nenhuma entrada ligada a dois controles.
/// </summary>
public static class ControllerProfileSerializer
{
    public const string Format = "controlfs-controller-profile";
    public const int MaxBytes = 64 * 1024;
    public const int MaxNameLength = 64;
    public const int MaxRawIndex = 127;
    private const int MaxItems = 32;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        MaxDepth = 4,
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };

    private static readonly Dictionary<string, PhysicalControl> ControlNames =
        MappingTargets.Allowed.ToDictionary(c => c.ToString(), c => c, StringComparer.Ordinal);

    private static readonly Dictionary<string, RawInputKind> KindNames =
        Enum.GetValues<RawInputKind>().ToDictionary(k => k.ToString(), k => k, StringComparer.Ordinal);

    /// <summary>Lê no máximo <see cref="MaxBytes"/> do fluxo; maior que isso é rejeitado sem ler o resto.</summary>
    public static ControllerProfile Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var buffer = new byte[MaxBytes + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0) total += read;
        return Parse(buffer.AsSpan(0, total));
    }

    public static ControllerProfile Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxBytes) throw new ControllerProfileException($"File is too large for a profile (maximum {MaxBytes / 1024} KB).");
        if (utf8.Length == 0) throw new ControllerProfileException("Empty file.");
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8.ToArray(), DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new ControllerProfileException("Not a valid controller profile (malformed JSON).", ex);
        }
        using (document)
        {
            try
            {
                return ReadProfile(document.RootElement);
            }
            catch (InvalidOperationException ex)
            {
                throw new ControllerProfileException("Controller profile contains invalid types.", ex);
            }
        }
    }

    public static byte[] Serialize(ControllerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Validate(profile);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("format", Format);
            w.WriteNumber("schemaVersion", ControllerProfile.CurrentSchemaVersion);
            w.WriteString("name", profile.Name);
            w.WriteStartObject("match");
            w.WriteString("guid", profile.Match.DeviceGuid);
            w.WriteNumber("vendorId", profile.Match.VendorId);
            w.WriteNumber("productId", profile.Match.ProductId);
            w.WriteEndObject();
            w.WriteStartArray("axes");
            foreach (var axis in profile.Axes.OrderBy(a => a.Index))
            {
                w.WriteStartObject();
                w.WriteNumber("index", axis.Index);
                w.WriteNumber("neutral", axis.Neutral);
                w.WriteNumber("deadzone", axis.Deadzone);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("bindings");
            foreach (var (control, binding) in profile.Bindings.OrderBy(b => b.Key))
            {
                w.WriteStartObject();
                w.WriteString("control", control.ToString());
                w.WriteString("kind", binding.Kind.ToString());
                w.WriteNumber("index", binding.Index);
                w.WriteNumber("direction", binding.Direction);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>Nome exibível e seguro: sem caracteres de controle, aparado, até <see cref="MaxNameLength"/>.</summary>
    public static string CleanName(string? name)
    {
        var builder = new StringBuilder();
        foreach (var c in name ?? string.Empty)
            if (!IsHidden(c)) builder.Append(c);
        var clean = builder.ToString().Trim();
        if (clean.Length > MaxNameLength) clean = clean[..MaxNameLength].TrimEnd();
        return clean.Length == 0 ? "Joystick" : clean;
    }

    /// <summary>Caracteres de controle e de formatação (ex.: inversão bidirecional) não entram no nome exibido.</summary>
    private static bool IsHidden(char c) => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    /// <summary>Mesmas regras do arquivo, para perfis montados em memória (o assistente nunca grava algo que não leria).</summary>
    public static void Validate(ControllerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Name.Length is 0 or > MaxNameLength || profile.Name.Any(IsHidden)) throw Invalid("name");
        ValidateMatch(profile.Match);
        if (profile.Axes.Count > MaxItems || profile.Bindings.Count > MaxItems) throw Invalid("too many items");
        var axisIndexes = new HashSet<int>();
        foreach (var axis in profile.Axes)
        {
            if (axis.Index is < 0 or > MaxRawIndex || !axisIndexes.Add(axis.Index)) throw Invalid("axis");
            if (!double.IsFinite(axis.Neutral) || axis.Neutral is < -1 or > 1) throw Invalid("axis neutral");
            if (!double.IsFinite(axis.Deadzone) || axis.Deadzone is < 0.05 or > 0.9) throw Invalid("deadzone");
        }
        var inputs = new HashSet<RawBinding>();
        foreach (var (control, binding) in profile.Bindings)
        {
            if (!MappingTargets.Allowed.Contains(control)) throw Invalid("control");
            if (binding.Index is < 0 or > MaxRawIndex) throw Invalid("index");
            var directionOk = binding.Kind switch
            {
                RawInputKind.Button => binding.Direction == 0,
                RawInputKind.Hat => HatDirections.IsSingle(binding.Direction),
                RawInputKind.Axis => binding.Direction is -1 or 1,
                _ => false,
            };
            if (!directionOk) throw Invalid("direction");
            if (!inputs.Add(binding)) throw new ControllerProfileException("Invalid profile: the same input is bound to two controls.");
        }
        foreach (var required in MappingTargets.Required)
            if (!profile.Bindings.ContainsKey(required))
                throw new ControllerProfileException("Incomplete profile: missing directions, confirm, or back.");
    }

    private static ControllerProfile ReadProfile(JsonElement root)
    {
        var props = Object(root, "profile", ["format", "schemaVersion", "name", "match", "axes", "bindings"], ["format", "schemaVersion", "name", "match", "bindings"]);
        if (props["format"].GetString() != Format) throw new ControllerProfileException("Not a ControlFS controller profile.");
        var version = Int(props["schemaVersion"], "version", 1, int.MaxValue);
        if (version > ControllerProfile.CurrentSchemaVersion) throw new ControllerProfileException("Profile was created by a newer version of ControlFS.");
        var name = props["name"].GetString() ?? throw Invalid("name");

        var m = Object(props["match"], "match", ["guid", "vendorId", "productId"], ["guid", "vendorId", "productId"]);
        var match = new ControllerMatch(m["guid"].GetString() ?? throw Invalid("GUID"), (ushort)Int(m["vendorId"], "vendor", 0, ushort.MaxValue), (ushort)Int(m["productId"], "product", 0, ushort.MaxValue));

        var axes = new List<AxisCalibration>();
        if (props.TryGetValue("axes", out var axesElement))
            foreach (var item in Items(axesElement, "axes"))
            {
                var a = Object(item, "axis", ["index", "neutral", "deadzone"], ["index", "neutral", "deadzone"]);
                axes.Add(new AxisCalibration(Int(a["index"], "axis", 0, MaxRawIndex), Number(a["neutral"], "neutral"), Number(a["deadzone"], "deadzone")));
            }

        var bindings = new Dictionary<PhysicalControl, RawBinding>();
        foreach (var item in Items(props["bindings"], "bindings"))
        {
            var b = Object(item, "binding", ["control", "kind", "index", "direction"], ["control", "kind", "index", "direction"]);
            if (!ControlNames.TryGetValue(b["control"].GetString() ?? string.Empty, out var control)) throw Invalid("control");
            if (!KindNames.TryGetValue(b["kind"].GetString() ?? string.Empty, out var kind)) throw Invalid("input kind");
            if (!bindings.TryAdd(control, new RawBinding(kind, Int(b["index"], "index", 0, MaxRawIndex), Int(b["direction"], "direction", -8, 8))))
                throw new ControllerProfileException("Invalid profile: a control appears twice.");
        }

        var profile = new ControllerProfile(name, match, bindings, axes) { SchemaVersion = version };
        Validate(profile);
        return profile with { SchemaVersion = ControllerProfile.CurrentSchemaVersion };
    }

    private static void ValidateMatch(ControllerMatch match)
    {
        if (match.DeviceGuid.Length != 0 && (match.DeviceGuid.Length != 32 || !match.DeviceGuid.All(char.IsAsciiHexDigit))) throw Invalid("GUID");
        if (match.DeviceGuid.Length == 0 && (match.VendorId == 0 || match.ProductId == 0))
            throw new ControllerProfileException("Profile is missing controller identification (GUID or vendor/product).");
    }

    private static Dictionary<string, JsonElement> Object(JsonElement element, string what, string[] allowed, string[] required)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Invalid(what);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw new ControllerProfileException($"Invalid profile: unknown field \"{Short(property.Name)}\".");
            if (!result.TryAdd(property.Name, property.Value))
                throw new ControllerProfileException($"Invalid profile: duplicate field \"{Short(property.Name)}\".");
        }
        foreach (var name in required)
            if (!result.ContainsKey(name)) throw new ControllerProfileException($"Invalid profile: missing \"{name}\".");
        return result;
    }

    private static JsonElement.ArrayEnumerator Items(JsonElement element, string what)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > MaxItems) throw Invalid(what);
        return element.EnumerateArray();
    }

    private static int Int(JsonElement element, string what, int min, int max)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value) || value < min || value > max) throw Invalid(what);
        return value;
    }

    private static double Number(JsonElement element, string what)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out var value) || !double.IsFinite(value)) throw Invalid(what);
        return value;
    }

    private static string Short(string text) => text.Length <= 24 ? text : text[..24] + "…";

    private static ControllerProfileException Invalid(string what) =>
        new(string.Create(CultureInfo.InvariantCulture, $"Invalid profile: {what} is not in the expected format."));
}
