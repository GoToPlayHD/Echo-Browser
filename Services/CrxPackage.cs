using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace EchoBrowser.Services
{
    /// <summary>Woher ein Erweiterungspaket nachweislich stammt (Ergebnis der Signaturprüfung).</summary>
    public enum CrxOrigin
    {
        /// <summary>Kein CRX3 (reines ZIP oder das alte CRX2 mit SHA-1): Herkunft und Unversehrtheit sind unbekannt.</summary>
        Unsigned,
        /// <summary>Gültig signiert mit dem Schlüssel des Entwicklers, aber nicht über den Chrome Web Store ausgeliefert.</summary>
        Developer,
        /// <summary>Zusätzlich mit dem Schlüssel des Chrome Web Store signiert.</summary>
        WebStore
    }

    /// <summary>Geprüfter Kopf eines Erweiterungspakets.</summary>
    /// <param name="ExtensionId">Durch die Signatur belegte ID, null bei unsignierten Paketen.</param>
    /// <param name="ArchiveOffset">Beginn des ZIP-Archivs in der Datei.</param>
    public sealed record CrxInfo(CrxOrigin Origin, string? ExtensionId, int ArchiveOffset);

    /// <summary>
    /// Liest und prüft Erweiterungspakete (.crx). Entspricht Chromiums crx_verifier.cc: Unterschrieben sind
    /// "CRX3 SignedData\0", die Länge von signed_header_data, signed_header_data und das ganze Archiv. Alle
    /// Unterschriften müssen stimmen, und eine davon muss zu dem Schlüssel gehören, aus dem die ID berechnet ist.
    /// </summary>
    public static class CrxPackage
    {
        // Grenzen gegen ZIP-Bomben. Die größten bekannten Erweiterungen (Wallets, Übersetzer) liegen entpackt bei gut 200 MB.
        public const long MaxUnpackedBytes = 1024L * 1024 * 1024;
        public const int MaxEntries = 50_000;

        private const int MaxHeaderBytes = 1024 * 1024;
        private const int MaxProofs = 16;

        private const int FieldRsaProof = 2;
        private const int FieldEcdsaProof = 3;
        private const int FieldSignedHeaderData = 10000;
        private const int FieldPublicKey = 1;
        private const int FieldSignature = 2;
        private const int FieldCrxId = 1;

        /// <summary>SHA-256 des Schlüssels, mit dem der Chrome Web Store Pakete signiert (kPublisherKeyHash in Chromium).</summary>
        private static readonly byte[] WebStoreKeyHash = Convert.FromHexString(
            "61F7F2A6BFCF74CD0BC1FE2497CC9B04254C658F79F2145392867EA8366367CF");

        /// <summary>
        /// Paket prüfen. Ein CRX3 mit falscher oder fehlender Unterschrift wird mit <see cref="InvalidDataException"/>
        /// abgelehnt; ZIP und CRX2 gelten als <see cref="CrxOrigin.Unsigned"/>.
        /// </summary>
        public static CrxInfo Verify(byte[] crx) => Verify(crx, WebStoreKeyHash);

        /// <param name="publisherKeyHash">Schlüssel des Web Store – Tests setzen einen eigenen ein.</param>
        internal static CrxInfo Verify(byte[] crx, ReadOnlySpan<byte> publisherKeyHash)
        {
            if (!IsCrx3(crx))
            {
                int zip = ExtensionService.FindZipSignatureOffset(crx);
                return zip >= 0 ? new CrxInfo(CrxOrigin.Unsigned, null, zip) : throw Invalid("kein ZIP-Archiv");
            }

            long headerSize = BitConverter.ToUInt32(crx, 8);
            if (headerSize > MaxHeaderBytes || 12 + headerSize >= crx.Length) throw Invalid("Kopf unvollständig");

            var header = new ReadOnlySpan<byte>(crx, 12, (int)headerSize);
            int archiveOffset = 12 + (int)headerSize;

            ReadOnlySpan<byte> signedData = default;
            var proofs = new List<(bool IsRsa, byte[] Key, byte[] Signature)>();
            foreach (var field in ProtobufFields.Read(header))
            {
                var value = header.Slice(field.Start, field.Length);
                switch (field.Number)
                {
                    case FieldSignedHeaderData:
                        signedData = value;
                        break;
                    case FieldRsaProof or FieldEcdsaProof:
                        if (proofs.Count == MaxProofs) throw Invalid("zu viele Unterschriften");
                        proofs.Add((field.Number == FieldRsaProof, Single(value, FieldPublicKey), Single(value, FieldSignature)));
                        break;
                }
            }

            byte[] crxId = Single(signedData, FieldCrxId);
            if (crxId.Length != 16) throw Invalid("ID fehlt");

            byte[] digest = SignedDigest(signedData, new ReadOnlySpan<byte>(crx, archiveOffset, crx.Length - archiveOffset));
            bool idProven = false, fromWebStore = false;
            foreach (var (isRsa, key, signature) in proofs)
            {
                if (!IsValidSignature(isRsa, key, signature, digest)) throw Invalid("Unterschrift ungültig");

                byte[] keyHash = SHA256.HashData(key);
                idProven |= keyHash.AsSpan(0, 16).SequenceEqual(crxId);
                fromWebStore |= keyHash.AsSpan().SequenceEqual(publisherKeyHash);
            }
            if (!idProven) throw Invalid("ID ist nicht unterschrieben");

            return new CrxInfo(fromWebStore ? CrxOrigin.WebStore : CrxOrigin.Developer,
                ExtensionUpdates.IdFromBytes(crxId), archiveOffset);
        }

        private static bool IsCrx3(byte[] data) =>
            data.Length >= 12 && data[0] == 'C' && data[1] == 'r' && data[2] == '2' && data[3] == '4' &&
            BitConverter.ToUInt32(data, 4) == 3;

        /// <summary>SHA-256 über genau die Bytes, die Chromium unterschreibt.</summary>
        internal static byte[] SignedDigest(ReadOnlySpan<byte> signedHeaderData, ReadOnlySpan<byte> archive)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData("CRX3 SignedData\0"u8);
            Span<byte> length = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)signedHeaderData.Length);
            hash.AppendData(length);
            hash.AppendData(signedHeaderData);
            hash.AppendData(archive);
            return hash.GetHashAndReset();
        }

        private static bool IsValidSignature(bool isRsa, byte[] key, byte[] signature, byte[] digest)
        {
            try
            {
                if (isRsa)
                {
                    using var rsa = RSA.Create();
                    rsa.ImportSubjectPublicKeyInfo(key, out _);
                    return rsa.VerifyHash(digest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }

                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(key, out _);
                return ecdsa.VerifyHash(digest, signature, DSASignatureFormat.Rfc3279DerSequence);
            }
            catch (CryptographicException)
            {
                return false; // unlesbarer Schlüssel oder Unterschrift
            }
        }

        private static byte[] Single(ReadOnlySpan<byte> message, int number)
        {
            foreach (var field in ProtobufFields.Read(message))
            {
                if (field.Number == number) return message.Slice(field.Start, field.Length).ToArray();
            }
            return Array.Empty<byte>();
        }

        /// <summary>
        /// Archiv entpacken: nur unterhalb des Zielordners und nur bis zu den Grenzen oben. Gezählt werden die
        /// tatsächlich entpackten Bytes – die Größenangaben im Archiv kann der Absender frei erfinden.
        /// </summary>
        public static void Extract(byte[] package, int archiveOffset, string destinationDirectory,
            long maxUnpackedBytes = MaxUnpackedBytes, int maxEntries = MaxEntries)
        {
            string root = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(root);

            using var stream = new MemoryStream(package, archiveOffset, package.Length - archiveOffset, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Count > maxEntries) throw new InvalidDataException(Tr.Get("Ext_ErrorCrxTooLarge"));

            long total = 0;
            var buffer = new byte[81920];
            foreach (var entry in archive.Entries)
            {
                string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || entry.FullName.Contains(':'))
                {
                    if (string.Equals(target + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase)) continue;
                    throw Invalid("Pfad außerhalb des Zielordners");
                }

                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var source = entry.Open();
                using var file = File.Create(target);
                int read;
                while ((read = source.Read(buffer)) > 0)
                {
                    total += read;
                    if (total > maxUnpackedBytes) throw new InvalidDataException(Tr.Get("Ext_ErrorCrxTooLarge"));
                    file.Write(buffer, 0, read);
                }
            }
        }

        private static InvalidDataException Invalid(string reason)
        {
            Log.Warn($"Erweiterungspaket abgelehnt: {reason}");
            return new InvalidDataException(Tr.Get("Ext_ErrorInvalidCrx"));
        }
    }

    /// <summary>Feld vom Typ »length-delimited« in einer Protobuf-Nachricht (Position relativ zur Nachricht).</summary>
    internal readonly record struct ProtobufField(int Number, int Start, int Length);

    /// <summary>Minimaler Protobuf-Leser für den CRX3-Kopf – nur so viel, wie dafür nötig ist.</summary>
    internal static class ProtobufFields
    {
        /// <summary>Alle Felder mit Längenangabe. Bei kaputten Daten endet die Liste vor der Fehlerstelle.</summary>
        public static List<ProtobufField> Read(ReadOnlySpan<byte> message)
        {
            var fields = new List<ProtobufField>();
            int pos = 0;
            while (pos < message.Length)
            {
                if (!TryReadVarint(message, ref pos, out ulong tag)) return fields;
                switch ((int)(tag & 7))
                {
                    case 0:
                        if (!TryReadVarint(message, ref pos, out _)) return fields;
                        break;
                    case 1:
                        pos += 8;
                        break;
                    case 2:
                        if (!TryReadVarint(message, ref pos, out ulong length) || length > (ulong)(message.Length - pos)) return fields;
                        if (tag >> 3 <= int.MaxValue) fields.Add(new ProtobufField((int)(tag >> 3), pos, (int)length));
                        pos += (int)length;
                        break;
                    case 5:
                        pos += 4;
                        break;
                    default:
                        return fields;
                }
            }
            return fields;
        }

        private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
        {
            value = 0;
            for (int shift = 0; shift < 64 && pos < data.Length; shift += 7)
            {
                byte b = data[pos++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return true;
            }
            return false;
        }
    }
}
