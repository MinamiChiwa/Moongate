using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MabiTool.Contracts;

namespace MabiTool.Providers.GitHubReleases;

/// <summary>
/// 发行身份登记的国内源：存储桶地址与签名索引的验签公钥。地址只用 HTTPS 默认端口，不带用户信息、
/// 查询与片段，路径以 <c>/</c> 结尾，主机名不是 IP 或 localhost；公钥为 ECDSA P-256 的 SubjectPublicKeyInfo（DER）。
/// 登记不完整或任一项不合规时 <see cref="Create"/> 返回空，按未登记处理（只走 GitHub）。
/// </summary>
public sealed class UpdateMirror
{
    private static readonly Regex KeyId = new(@"\A[a-z0-9-]{1,32}\z", RegexOptions.CultureInvariant);
    // prime256v1 的 OID（DER 编码），P-256 公钥的 SubjectPublicKeyInfo 必含它。
    private static readonly byte[] P256Oid = Convert.FromHexString("06082A8648CE3D030107");
    private readonly Dictionary<string, byte[]> keys;

    private UpdateMirror(Uri baseUri, Dictionary<string, byte[]> keys)
    {
        BaseUri = baseUri;
        this.keys = keys;
    }

    public Uri BaseUri { get; }
    public Uri IndexUri => new(BaseUri, "stable/latest.json");
    public Uri SignatureUri => new(BaseUri, "stable/latest.json.sig");

    internal bool TryGetKey(string id, out byte[] subjectPublicKeyInfo) => keys.TryGetValue(id, out subjectPublicKeyInfo!);

    public static UpdateMirror? Create(string? baseUri, IEnumerable<(string? Id, string? PublicKey)>? keys)
    {
        if (baseUri is not { Length: > 0 and <= 512 } || keys is null || baseUri.Contains('?') || baseUri.Contains('#') ||
            !Uri.TryCreate(baseUri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo) || !uri.AbsolutePath.EndsWith('/') || uri.HostNameType != UriHostNameType.Dns ||
            uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            return null;
        var parsed = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, publicKey) in keys)
        {
            if (id is null || !KeyId.IsMatch(id) || parsed.ContainsKey(id) || publicKey is null) return null;
            try
            {
                var der = Convert.FromBase64String(publicKey);
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(der, out var read);
                if (read != der.Length || ecdsa.KeySize != 256 || der.AsSpan().IndexOf(P256Oid) < 0) return null;
                parsed[id] = der;
            }
            catch (Exception error) when (error is FormatException or CryptographicException) { return null; }
        }
        return parsed.Count == 0 ? null : new UpdateMirror(uri, parsed);
    }
}

/// <summary>签名索引记录的一个文件：字节数与小写 SHA-256。</summary>
public sealed record MirrorFile(long Length, string Sha256);

/// <summary>签名索引记录的正式发行：版本、标签与文件（名称到长度与哈希）。文件地址为 <c>&lt;baseUri&gt;releases/&lt;标签&gt;/&lt;文件名&gt;</c>。</summary>
public sealed record MirrorRelease(Uri BaseUri, ReleaseVersion Version, string Tag, IReadOnlyDictionary<string, MirrorFile> Files)
{
    public Uri FileUri(string name) => new(BaseUri, "releases/" + Uri.EscapeDataString(Tag) + "/" + Uri.EscapeDataString(name));

    /// <summary>文件在索引里且字节数与 SHA-256 都与记录一致。</summary>
    public bool Matches(string name, byte[] bytes) =>
        Files.TryGetValue(name, out var file) && file.Length == bytes.LongLength &&
        Convert.ToHexString(SHA256.HashData(bytes)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 国内源签名索引 <c>stable/latest.json</c> 与签名 <c>stable/latest.json.sig</c> 的核对。签名为 JSON
/// <c>{"keyId","algorithm":"ecdsa-p256-sha256","signature"}</c>，<c>signature</c> 是对索引原始字节（SHA-256）的 IEEE P1363 签名（r‖s 共 64 字节）的 Base64；
/// <c>keyId</c> 须是发行身份登记的公钥。索引字段：<c>schemaVersion</c>=1、<c>product</c>=Moongate、<c>channel</c>=stable、正式版本 <c>version</c>、
/// <c>tag</c>=<c>v&lt;版本&gt;</c>、<c>publishedAt</c> 与至多 64 个文件（<c>name</c>、<c>length</c>、<c>sha256</c>），文件须含完整包与 <c>.sha256</c>，
/// 名称只能是完整包名、以“完整包名 + .”开头的附属资产或该版本的两份更新说明，不重复。
/// </summary>
public static class MirrorIndex
{
    public const int MaximumIndexBytes = 64 * 1024;
    public const int MaximumSignatureBytes = 4 * 1024;
    public const string Algorithm = "ecdsa-p256-sha256";
    private const int MaximumFiles = 64;
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 8, CommentHandling = JsonCommentHandling.Disallow };
    private static readonly Regex FileName = new(@"\A[0-9A-Za-z._+\-]{1,255}\z", RegexOptions.CultureInvariant);

    /// <summary>验签并核对索引格式，返回索引记录的发行；任一不符时以 <c>update.releaseMetadataInvalid</c>（来源 relay）拒绝。</summary>
    public static MirrorRelease Verify(UpdateMirror mirror, byte[] index, byte[] signature)
    {
        if (index.Length is 0 or > MaximumIndexBytes || signature.Length is 0 or > MaximumSignatureBytes) throw Invalid();
        try
        {
            using (var envelope = JsonDocument.Parse(signature, Options))
            {
                var root = envelope.RootElement;
                if (root.ValueKind != JsonValueKind.Object || Text(root, "keyId") is not { } keyId || Text(root, "algorithm") != Algorithm ||
                    Text(root, "signature") is not { } encoded || !mirror.TryGetKey(keyId, out var publicKey))
                    throw Invalid();
                var raw = Convert.FromBase64String(encoded);
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(publicKey, out _);
                if (raw.Length != 64 || !ecdsa.VerifyData(index, raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                    throw Invalid();
            }
            using var document = JsonDocument.Parse(index, Options);
            var release = document.RootElement;
            if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("schemaVersion", out var schema) ||
                schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var schemaVersion) || schemaVersion != 1 || Text(release, "product") != "Moongate" ||
                Text(release, "channel") != "stable" || !ReleaseVersion.TryParse(Text(release, "version"), out var version) || version.IsPrerelease ||
                Text(release, "tag") != "v" + version ||
                !DateTimeOffset.TryParse(Text(release, "publishedAt"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _) ||
                !release.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() is 0 or > MaximumFiles)
                throw Invalid();
            var package = GitHubReleaseSource.AssetName(version);
            var notes = "release-notes-" + version;
            var entries = new Dictionary<string, MirrorFile>(StringComparer.Ordinal);
            foreach (var file in files.EnumerateArray())
            {
                if (file.ValueKind != JsonValueKind.Object || Text(file, "name") is not { } name || !FileName.IsMatch(name) ||
                    !(name == package || name.StartsWith(package + ".", StringComparison.Ordinal) || name == notes + ".md" || name == notes + ".zh-TW.md") ||
                    !file.TryGetProperty("length", out var length) || length.ValueKind != JsonValueKind.Number || !length.TryGetInt64(out var bytes) || bytes < 1 ||
                    Text(file, "sha256") is not { Length: 64 } sha256 || !sha256.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f') ||
                    !entries.TryAdd(name, new MirrorFile(bytes, sha256)))
                    throw Invalid();
            }
            if (!entries.ContainsKey(package) || !entries.ContainsKey(package + ".sha256")) throw Invalid();
            return new MirrorRelease(mirror.BaseUri, version, "v" + version, entries);
        }
        catch (Exception error) when (error is JsonException or FormatException or CryptographicException) { throw Invalid(); }
    }

    private static string? Text(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static UpdateSourceException Invalid() =>
        new("update.releaseMetadataInvalid", [new UpdateSourceFailure(UpdateSourceKind.Relay, "update.releaseMetadataInvalid", null)]);
}
