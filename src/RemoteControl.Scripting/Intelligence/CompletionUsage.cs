using System.Buffers;
using System.Text;
using System.Text.Json;

namespace RemoteControl.Scripting.Intelligence;

/// <summary>
/// How much the user picked each completion, so that what is used most comes first among proposals that match equally well.
/// The table keeps names only: a key is <c>"&lt;receiver&gt;.&lt;name&gt;"</c> (<c>player.account</c>, <c>util.show</c>) or
/// <c>"&lt;name&gt;"</c> (<c>gamma</c>), without case, never the text of a script or a class. See <see cref="KeyFor"/> and
/// <see cref="CompletionItem.UsageKey"/>.
/// </summary>
/// <remarks>
/// <para>
/// A weight is a use count with an exponential decay: every <see cref="Record"/> multiplies the whole table by a constant factor
/// of 0.5^(1/<see cref="HalfLifeRecords"/>) (about 0.9931) and then adds one to the recorded key, so 100 records of other keys
/// halve the weight of an old key, 200 quarter it, and a key used again and again settles near 1 / (1 - factor^period). Recent
/// use therefore weighs more than old use, and a key used three times long ago loses to one used once just now.
/// </para>
/// <para>
/// The decay costs O(1) per record: the table keeps weights in a growing unit (each record's gain is the previous gain divided
/// by the factor) and divides by the current gain when a weight is read; the unit is renormalised long before it can overflow.
/// At most <see cref="MaximumKeys"/> keys are kept: when a record would pass the limit, the least used keys are dropped in one
/// batch (down to 90 percent of the limit), so the cost of the sort is shared by hundreds of records.
/// </para>
/// <para>
/// The table is not thread-safe: one thread owns it (the UI thread in the program), like every other state of the editor. It
/// does no input or output; <see cref="ToJson"/> and <see cref="FromJson"/> give and take the text that the caller keeps.
/// </para>
/// </remarks>
public sealed class CompletionUsage
{
    /// <summary>The most keys the table holds; over it the least used keys are dropped.</summary>
    public const int MaximumKeys = 5000;

    /// <summary>How many records of other keys halve the weight of a key.</summary>
    public const int HalfLifeRecords = 100;

    /// <summary>The longest key, in characters; a longer key is ignored.</summary>
    public const int MaximumKeyLength = 128;

    /// <summary>The most characters of JSON <see cref="FromJson"/> reads; more gives an empty table.</summary>
    public const int MaximumJsonLength = 1024 * 1024;

    // The factor of one record.
    private static readonly double Decay = Math.Pow(0.5, 1.0 / HalfLifeRecords);

    // Beyond this unit the stored weights are scaled back to a unit of one (about every 33 000 records).
    private const double RenormalizeAbove = 1e100;

    // A weight below this is not worth keeping.
    private const double NegligibleScore = 1e-9;

    // A weight read from a file is limited to this, so that a hand-written file cannot make a key unbeatable.
    private const double MaximumLoadedScore = 1e9;

    // The size a trim goes down to.
    private const int TrimTarget = MaximumKeys / 10 * 9;

    private readonly Dictionary<string, double> _stored = new(StringComparer.Ordinal);

    // The unit of the stored weights: a weight is stored / _gain.
    private double _gain = 1;

    /// <summary>How many keys the table holds, at most <see cref="MaximumKeys"/>.</summary>
    public int Count => _stored.Count;

    /// <summary>
    /// The key of a completion: <c>"receiver.name"</c>, or the name alone when there is no receiver, folded to lower case.
    /// </summary>
    /// <param name="receiver">The kind of object before the dot (<c>player</c>, a class name ...), or empty.</param>
    /// <param name="name">The name of the member, function or word.</param>
    /// <returns>The key, in lower case; <see cref="Record"/> ignores it when it is too long or has a control character.</returns>
    public static string KeyFor(string receiver, string name)
    {
        name ??= string.Empty;
        return string.IsNullOrEmpty(receiver) ? name.ToLowerInvariant() : (receiver + "." + name).ToLowerInvariant();
    }

    /// <summary>
    /// Counts one use of a key: the whole table decays by one step, then the key gains one. A key that is empty, longer than
    /// <see cref="MaximumKeyLength"/> or has a control character is ignored (and the table does not decay). Names compare
    /// without case.
    /// </summary>
    /// <param name="key">The key of the completion that was picked.</param>
    public void Record(string key)
    {
        if (!TryFold(key, out string folded))
        {
            return;
        }

        _gain /= Decay;
        if (_gain > RenormalizeAbove)
        {
            Renormalize();
        }

        _stored[folded] = _stored.GetValueOrDefault(folded) + _gain;
        if (_stored.Count > MaximumKeys)
        {
            Trim();
        }
    }

    /// <summary>The weight of a key now: 0 for a key that is unknown, empty or invalid, otherwise positive and finite.</summary>
    /// <param name="key">The key, as given to <see cref="Record"/>.</param>
    /// <returns>The weight; a key recorded just now and never before weighs 1.</returns>
    public double Score(string key)
    {
        return TryFold(key, out string folded) && _stored.TryGetValue(folded, out double stored) ? stored / _gain : 0;
    }

    /// <summary>The table as compact JSON: <c>{"v":1,"s":{"key":weight,...}}</c>, the most used first. Names only.</summary>
    /// <returns>The JSON text.</returns>
    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Min(_stored.Count * 24 + 32, 256 * 1024));
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            writer.WriteStartObject("s");
            foreach (KeyValuePair<string, double> pair in _stored.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal))
            {
                double score = pair.Value / _gain;
                if (double.IsFinite(score) && score >= NegligibleScore)
                {
                    writer.WriteNumber(pair.Key, score);
                }
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Reads a table written by <see cref="ToJson"/>. Anything else (null, empty, garbage, a different version, more than
    /// <see cref="MaximumJsonLength"/> characters, nesting deeper than a table needs) gives an empty table and never throws.
    /// A key that <see cref="Record"/> would ignore, and a weight that is not a finite positive number, are dropped; a weight is
    /// limited to one thousand million; over <see cref="MaximumKeys"/> the highest weights are kept.
    /// </summary>
    /// <param name="json">The JSON text.</param>
    /// <returns>The table.</returns>
    public static CompletionUsage FromJson(string json)
    {
        var usage = new CompletionUsage();
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumJsonLength)
        {
            return usage;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(Encoding.UTF8.GetBytes(json), new JsonDocumentOptions { MaxDepth = 8 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out JsonElement version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out int number) || number != 1)
            {
                return usage;
            }

            if (root.TryGetProperty("s", out JsonElement scores) && scores.ValueKind == JsonValueKind.Object)
            {
                usage.Load(scores);
            }

            return usage;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            return new CompletionUsage();
        }
    }

    private void Load(JsonElement scores)
    {
        foreach (JsonProperty property in scores.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetDouble(out double score)
                || !double.IsFinite(score) || score <= 0 || !TryFold(property.Name, out string folded))
            {
                continue;
            }

            score = Math.Min(score, MaximumLoadedScore);
            if (score >= NegligibleScore && score > _stored.GetValueOrDefault(folded))
            {
                _stored[folded] = score;
            }
        }

        if (_stored.Count > MaximumKeys)
        {
            Trim();
        }
    }

    // A key without case; false for one that is empty, too long or has a control character.
    private static bool TryFold(string? key, out string folded)
    {
        folded = string.Empty;
        if (string.IsNullOrEmpty(key) || key.Length > MaximumKeyLength)
        {
            return false;
        }

        foreach (char character in key)
        {
            if (char.IsControl(character))
            {
                return false;
            }
        }

        folded = key.ToLowerInvariant();
        return true;
    }

    // Takes the unit back to one without changing any weight, and forgets what has faded to nothing.
    private void Renormalize()
    {
        double scale = 1 / _gain;
        foreach (string key in _stored.Keys.ToArray())
        {
            double value = _stored[key] * scale;
            if (value < NegligibleScore)
            {
                _stored.Remove(key);
            }
            else
            {
                _stored[key] = value;
            }
        }

        _gain = 1;
    }

    // Drops the least used keys down to the trim target in one batch.
    private void Trim()
    {
        KeyValuePair<string, double>[] pairs = [.. _stored];
        Array.Sort(pairs, static (left, right) =>
        {
            int order = left.Value.CompareTo(right.Value);
            return order != 0 ? order : string.CompareOrdinal(left.Key, right.Key);
        });
        for (int index = 0; index < pairs.Length - TrimTarget; index++)
        {
            _stored.Remove(pairs[index].Key);
        }
    }
}
