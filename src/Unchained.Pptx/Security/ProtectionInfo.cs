using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Unchained.Ooxml.Security;
using Unchained.Pptx.Core.Xml;

namespace Unchained.Pptx.Security;

/// <summary>
///     Exposes the protection state of a presentation and provides methods to manage
///     encryption and write-protection.
/// </summary>
public sealed class ProtectionInfo
{
    private const int WriteProtectionSpinCount = 100_000;

    private static readonly XName VerifierName = PmlNames.ModifyVerifier;

    /// <summary>
    ///     <see langword="true" /> when the presentation file was loaded from an encrypted
    ///     (password-protected) source. Encrypt the saved output by setting
    ///     <see cref="Models.SaveOptions.Password" /> at save time.
    /// </summary>
    public bool IsEncrypted { get; internal set; }

    /// <summary>
    ///     <see langword="true" /> when the presentation has a write-protection password.
    ///     PowerPoint requires the correct password to enable editing; the file itself is
    ///     <em>not</em> encrypted. Use <see cref="Models.SaveOptions.Password" /> for full
    ///     file encryption.
    /// </summary>
    public bool IsWriteProtected => Verifier != null;

    /// <summary>
    ///     When <see langword="true" />, PowerPoint suggests opening the file in read-only mode.
    ///     Advisory only — does not encrypt or prevent opening the file.
    /// </summary>
    public bool ReadOnlyRecommended { get; set; }

    // The p:modifyVerifier of presentation.xml, as loaded or as SetWriteProtection made it.
    internal XElement? Verifier { get; set; }

    /// <summary>
    ///     Sets a write-protection password.
    ///     The verifier hash is stored in <c>presentation.xml</c>; the file itself is not encrypted.
    /// </summary>
    public void SetWriteProtection(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = new byte[16];
        RandomNumberGenerator.Fill(salt);
        var hash = Hash(HashAlgorithmName.SHA512, password, salt, WriteProtectionSpinCount, false);
        // The form that PowerPoint writes.
        Verifier = new XElement(
            VerifierName,
            new XAttribute("cryptProviderType", "rsaAES"),
            new XAttribute("cryptAlgorithmClass", "hash"),
            new XAttribute("cryptAlgorithmType", "typeAny"),
            new XAttribute("cryptAlgorithmSid", "14"), // SHA-512
            new XAttribute(AgileEncryption.SpinCountAttribute, WriteProtectionSpinCount),
            new XAttribute("saltData", Convert.ToBase64String(salt)),
            new XAttribute("hashData", Convert.ToBase64String(hash))
        );
    }

    /// <summary>Removes write-protection from the presentation.</summary>
    public void RemoveWriteProtection() => Verifier = null;

    /// <summary>
    ///     Verifies <paramref name="password" /> against the stored write-protection verifier.
    ///     Returns <see langword="false" /> when write-protection is not active.
    /// </summary>
    public bool CheckWriteProtection(string password)
    {
        if (Verifier is not { } verifier)
            return false;

        // PowerPoint writes saltData, hashData and spinCount; the newer form has saltValue, hashValue and spinValue.
        var salt = (string?)verifier.Attribute("saltData") ?? (string?)verifier.Attribute(AgileEncryption.SaltValueAttribute);
        var expected = (string?)verifier.Attribute("hashData") ?? (string?)verifier.Attribute("hashValue");
        var spinCount = (int?)verifier.Attribute(AgileEncryption.SpinCountAttribute) ?? (int?)verifier.Attribute("spinValue") ?? 0;
        var sid = (string?)verifier.Attribute("cryptAlgorithmSid");
        HashAlgorithmName? algorithm = (sid ?? (string?)verifier.Attribute("algorithmName")) switch
        {
            "4" or "SHA-1" or "SHA1" => HashAlgorithmName.SHA1,
            "12" or "SHA-256" or "SHA256" => HashAlgorithmName.SHA256,
            "13" or "SHA-384" or "SHA384" => HashAlgorithmName.SHA384,
            "14" or "SHA-512" or "SHA512" => HashAlgorithmName.SHA512,
            _ => null
        };
        if (salt == null || expected == null || algorithm == null)
            return false;

        // Earlier versions of this library put the iteration number before the hash, and mixed the two forms.
        var isEarlierForm = sid != null && verifier.Attribute(AgileEncryption.SaltValueAttribute) != null;
        var actual = Hash(algorithm.Value, password, Convert.FromBase64String(salt), spinCount, isEarlierForm);
        return CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(expected), actual);
    }

    // H0 = H(salt + password), then spinCount times Hn = H(Hn-1 + n), as PowerPoint computes it.
    private static byte[] Hash(HashAlgorithmName algorithm, string password, byte[] salt, int spinCount, bool iteratorFirst)
    {
        var hash = CryptographicOperations.HashData(algorithm, (byte[])[.. salt, .. Encoding.Unicode.GetBytes(password)]);
        var buffer = new byte[hash.Length + sizeof(int)];
        for (var i = 0; i < spinCount; i++)
        {
            hash.CopyTo(buffer, iteratorFirst ? sizeof(int) : 0);
            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(iteratorFirst ? 0 : hash.Length), i);
            _ = CryptographicOperations.HashData(algorithm, buffer, hash);
        }

        return hash;
    }
}
