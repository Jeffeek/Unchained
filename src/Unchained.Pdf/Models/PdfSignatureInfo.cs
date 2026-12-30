using System.Security.Cryptography.X509Certificates;

namespace Unchained.Pdf.Models;

/// <summary>
///     Information about a digital signature found in a PDF document,
///     including the result of cryptographic verification.
/// </summary>
public sealed class PdfSignatureInfo
{
    /// <summary>Common name of the signer extracted from the certificate subject.</summary>
    public string SignerName { get; init; } = string.Empty;

    /// <summary>Reason for signing declared by the signer, or <see langword="null" />.</summary>
    public string? Reason { get; init; }

    /// <summary>Location declared by the signer, or <see langword="null" />.</summary>
    public string? Location { get; init; }

    /// <summary>
    ///     Claimed signing time, or <see langword="null" /> if not present. For a document time-stamp that verifies, the
    ///     time that the time-stamp token states.
    /// </summary>
    public DateTimeOffset? SigningTime { get; init; }

    /// <summary>Name of the signature form field.</summary>
    public string FieldName { get; init; } = string.Empty;

    /// <summary>
    ///     <see langword="true" /> when the signed bytes are intact and nothing was changed after signing, apart from
    ///     further signatures and data for validating them (<c>/DSS</c>). A signature that certifies a final document
    ///     (ISO 32000-1 §12.8.2.2, <c>/P 1</c>) allows only validation data and document time-stamps. When the first
    ///     signature of the file certifies it with <c>/P 2</c> or <c>/P 3</c>, filling in form fields that are neither
    ///     read-only nor locked is allowed too. <c>/P 3</c> also allows annotations to be added, changed and removed,
    ///     except form widgets, and annotations with an action or a script (<c>/A</c>, <c>/AA</c>, 3D, rich media) that are new or changed.
    ///     <see langword="false" /> when the signature does not verify, or when the file was extended afterwards;
    ///     <see cref="IsSignedRevisionValid" /> and <see cref="CoversWholeDocument" /> tell these apart.
    /// </summary>
    public bool IsSignatureValid { get; init; }

    /// <summary>
    ///     <see langword="true" /> when the cryptographic signature over its own byte ranges is valid,
    ///     regardless of anything that was appended to the file later.
    /// </summary>
    public bool IsSignedRevisionValid { get; init; }

    /// <summary>
    ///     <see langword="true" /> when the signed byte ranges cover the entire file except the signature
    ///     value itself (ISO 32000-1 §12.8.1).
    /// </summary>
    public bool CoversWholeDocument { get; init; }

    /// <summary>
    ///     <see langword="true" /> when the signer's certificate chain validates successfully.
    /// </summary>
    public bool IsCertificateValid { get; init; }

    /// <summary>Reason why validation failed, or <see langword="null" /> when valid.</summary>
    public string? ValidationError { get; init; }

    /// <summary>The signer's end-entity certificate, or <see langword="null" /> if unavailable.</summary>
    public X509Certificate2? Certificate { get; init; }
}
