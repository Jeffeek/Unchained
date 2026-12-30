using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Shouldly;
using Unchained.Ooxml.Security;
using Xunit;

namespace Unchained.Ooxml.Tests.UnitTests.Security;

public sealed class AgileEncryptionTests
{
    [Fact]
    public void Encrypt_NamesTheAttributesAsMsOffCryptoDoes()
    {
        var info = CfbDocument.Read(AgileEncryption.Encrypt([1, 2, 3], "secret"))[OoxmlTestConstants.EncryptionInfoStream];

        Encoding.UTF8.GetString(info).ShouldContain("encryptedVerifierHashValue=");
    }

    [Fact]
    public void Decrypt_ReturnsWhatWasEncrypted()
    {
        var data = new byte[100_000];
        new Random(42).NextBytes(data);

        AgileEncryption.Decrypt(AgileEncryption.Encrypt(data, "secret"), "secret").ShouldBe(data);
    }

    // Earlier versions of this library named the verifier hash attribute without "Value".
    [Fact]
    public void Decrypt_ReadsTheAttributeNameOfAnEarlierVersion()
    {
        var streams = CfbDocument.Read(AgileEncryption.Encrypt([1, 2, 3], "secret"));
        var info = streams[OoxmlTestConstants.EncryptionInfoStream];
        var xml = Encoding.UTF8.GetString(info.AsSpan(8)).Replace("encryptedVerifierHashValue=", "encryptedVerifierHash=", StringComparison.Ordinal);
        var earlier = CfbDocument.Write(
            [
                (OoxmlTestConstants.EncryptionInfoStream, [.. info.AsSpan(0, 8), .. Encoding.UTF8.GetBytes(xml)]),
                (OoxmlTestConstants.EncryptedPackageStream, streams[OoxmlTestConstants.EncryptedPackageStream])
            ]
        );

        AgileEncryption.Decrypt(earlier, "secret").ShouldBe(new byte[] { 1, 2, 3 });
    }

    // The integrity check as [MS-OFFCRYPTO] §2.3.4.14 defines it. PowerPoint refuses a file that fails it.
    [Fact]
    public void Encrypt_WritesAnIntegrityValueThatMatchesThePackage()
    {
        var streams = CfbDocument.Read(AgileEncryption.Encrypt([1, 2, 3], "secret"));
        var xml = XDocument.Parse(Encoding.UTF8.GetString(streams[OoxmlTestConstants.EncryptionInfoStream].AsSpan(8))).Root!;
        XNamespace e = "http://schemas.microsoft.com/office/2006/encryption", p = "http://schemas.microsoft.com/office/2006/keyEncryptor/password";
        var (data, key, integrity) = (xml.Element(e + "keyData")!, xml.Descendants(p + "encryptedKey").Single(), xml.Element(e + "dataIntegrity")!);

        var hash = Hash(Value(key, "saltValue"), Encoding.Unicode.GetBytes("secret"));
        for (var i = 0; i < (int)key.Attribute("spinCount")!; i++)
            hash = Hash(BitConverter.GetBytes(i), hash);
        var documentKey = Decrypt(Value(key, "encryptedKeyValue"), Hash(hash, [0x14, 0x6e, 0x0b, 0xe7, 0xab, 0xac, 0xd0, 0xd6])[..32], Value(key, "saltValue"));
        var hmacKey = Decrypt(Value(integrity, "encryptedHmacKey"), documentKey, Hash(Value(data, "saltValue"), [0x5f, 0xb2, 0xad, 0x01, 0x0c, 0xb9, 0xe1, 0xf6])[..16]);
        var expected = Decrypt(Value(integrity, "encryptedHmacValue"), documentKey, Hash(Value(data, "saltValue"), [0xa0, 0x67, 0x7f, 0x02, 0xb2, 0x2c, 0x84, 0x33])[..16]);

        HMACSHA512.HashData(hmacKey[..64], streams[OoxmlTestConstants.EncryptedPackageStream]).ShouldBe(expected[..64]);

        static byte[] Value(XElement element, string name) => Convert.FromBase64String((string)element.Attribute(name)!);

        static byte[] Hash(byte[] first, byte[] second) => SHA512.HashData([.. first, .. second]);

        static byte[] Decrypt(byte[] cipher, byte[] key, byte[] iv)
        {
            using var aes = Aes.Create();
            aes.Key = key;
            return aes.DecryptCbc(cipher, iv, PaddingMode.None);
        }
    }
}
