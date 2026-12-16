using System.Buffers.Binary;
using System.Globalization;

namespace MabiTool.Providers.TwObservation.Combat;

public sealed record TwCharacterIdentity(ulong EntityId, ulong CharacterId);

/// <summary>按当前台服字段前缀关联完整角色 ID；停止在 CharacterId 后，不读取名称及显示数据。</summary>
public static class TwCharacterAppearance
{
    private const string RootType = "Shared.Protocols.Replications.GroupReplicatedDatas.CharacterPublicReplicatedData";

    public static ulong DecodePersonalId(ReadOnlySpan<byte> body)
    {
        if (body.Length is < 8 or > TwGameProtocol.MaximumBody)
            throw new InvalidDataException("Invalid personal identity extent");
        var id = BinaryPrimitives.ReadUInt64LittleEndian(body);
        return id != 0 ? id : throw new InvalidDataException("Missing personal identity");
    }

    /// <param name="schemas">解码字段表（<see cref="TwWireSchemas.Character"/> 视图）；为空时用内置基线。</param>
    public static TwCharacterIdentity Decode(ReadOnlySpan<byte> body, TwWireSchemas? schemas = null)
    {
        if (body.Length > TwGameProtocol.MaximumBody) throw new InvalidDataException("Character prefix exceeds budget");
        try
        {
            var reader = new TwGameProtocol.WireReader(body.ToArray(), (schemas ?? TwWireSchemas.Baseline)[TwWireSchemas.Character]);
            var value = (Dictionary<string, object?>)reader.Value(RootType)!;
            var entity = Convert.ToUInt64(value["Id"], CultureInfo.InvariantCulture);
            var identity = (Dictionary<string, object?>)value["CharacterIdentity"]!;
            var character = (Dictionary<string, object?>)identity["CharacterId"]!;
            var characterId = unchecked((ulong)Convert.ToInt64(character["int64Value"], CultureInfo.InvariantCulture));
            if (entity == 0 || characterId == 0) throw new InvalidDataException("Missing character identity");
            return new(entity, characterId);
        }
        catch (Exception error) when (error is OverflowException or InvalidCastException or KeyNotFoundException or System.Text.DecoderFallbackException)
        { throw new InvalidDataException("Invalid character prefix", error); }
    }
}
