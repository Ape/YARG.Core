// pattern: Imperative Shell
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace YARG.Core.Song.Supplements
{
    /// <summary>A stable open ZIP snapshot. Index reads never inflate asset payloads.</summary>
    public sealed class SupplementPackage : IDisposable
    {
        internal const int MAX_MANIFEST_BYTES = 64 * 1024 * 1024;
        internal const int MAX_DTA_BYTES = 32 * 1024 * 1024;
        internal const long MAX_ASSET_BYTES = 1024L * 1024 * 1024;
        internal const int MAX_ENTRIES = 200000;
        private readonly ZipArchive _archive;
        private readonly SupplementPackageIndex _index;
        private IReadOnlyDictionary<string, SupplementAsset> _assets => _index.AssetMap;
        private byte[] _dta => _index.Dta;
        public SupplementSourceKind Kind => _index.Kind;
        public string ManifestHash => _index.ManifestHash;
        public byte[] DtaBytes => (byte[])_dta.Clone();
        public string DtaPath => _index.DtaPath;
        public IReadOnlyList<string> Definitions => _index.Definitions;
        public IReadOnlyList<SupplementAsset> Assets => _index.Assets;

        private SupplementPackage(ZipArchive archive)
        {
            _archive = archive;
            if (archive.Entries.Count > MAX_ENTRIES) throw new InvalidDataException("Too many package entries.");
            var entryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                SupplementPaths.Validate(entry.FullName);
                if (!entryPaths.Add(entry.FullName)) throw new InvalidDataException("Duplicate package entry: " + entry.FullName);
            }
            byte[] manifestBytes = ReadBounded(Required("manifest.json"), MAX_MANIFEST_BYTES);
            string manifestHash = Hash(manifestBytes);
            byte[] currentDta = ReadBounded(Required("sources/original.dta"), MAX_DTA_BYTES);
            _index = SupplementPackageIndex.Parse(manifestBytes, manifestHash, currentDta);
            foreach (var asset in Assets)
                if (Required(asset.Blob).Length != asset.Length)
                    throw new InvalidDataException("Asset length differs from manifest: " + asset.Path);
        }

        public static SupplementPackage Open(string path)
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            ZipArchive? archive = null;
            try { archive = new ZipArchive(stream, ZipArchiveMode.Read); return new SupplementPackage(archive); }
            catch (Exception error) when (error is JsonException || error is DecoderFallbackException) { archive?.Dispose(); stream.Dispose(); throw new InvalidDataException("Invalid package manifest.", error); }
            catch { archive?.Dispose(); stream.Dispose(); throw; }
        }
        public bool ContainsAsset(string relativePath) => _assets.ContainsKey(relativePath);
        public bool TryGetAsset(string relativePath, out SupplementAsset asset) => _assets.TryGetValue(relativePath, out asset!);
        public byte[] ReadAsset(string relativePath)
        {
            if (!_assets.TryGetValue(relativePath, out var asset)) throw new FileNotFoundException("Package asset missing: " + relativePath);
            byte[] bytes;
            lock (_archive) bytes = ReadBounded(Required(asset.Blob), asset.Length);
            if (bytes.LongLength != asset.Length || Hash(bytes) != asset.Sha256) throw new InvalidDataException("Package asset digest mismatch: " + relativePath);
            return bytes;
        }
        private ZipArchiveEntry Required(string name) => _archive.GetEntry(name) ?? throw new InvalidDataException("Missing package entry: " + name);
        internal static byte[] ReadBounded(ZipArchiveEntry entry, long limit)
        {
            if (entry.Length < 0 || entry.Length > limit || entry.Length > int.MaxValue) throw new InvalidDataException("Package entry exceeds size limit: " + entry.FullName);
            using var source = entry.Open();
            byte[] bytes = new byte[(int)entry.Length];
            int position = 0;
            while (position < bytes.Length)
            {
                int count = source.Read(bytes, position, bytes.Length - position);
                if (count == 0) throw new InvalidDataException("Truncated package entry: " + entry.FullName);
                position += count;
            }
            if (source.ReadByte() != -1) throw new InvalidDataException("Expanded package entry exceeds declared length: " + entry.FullName);
            return bytes;
        }
        internal static string Hash(byte[] bytes)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
        public void Dispose() => _archive.Dispose();
    }
}
