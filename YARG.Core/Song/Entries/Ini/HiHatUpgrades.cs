using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MoonscraperChartEditor.Song.IO;
using YARG.Core.Chart;
using YARG.Core.Extensions;
using YARG.Core.IO;
using YARG.Core.Logging;
using YARG.Core.Song.Supplements;
using MidiFile = Melanchall.DryWetMidi.Core.MidiFile;
using TrackChunk = Melanchall.DryWetMidi.Core.TrackChunk;

namespace YARG.Core.Song
{
    // One source per scan. DTA entries borrow their text spans from the owned buffer.
    internal sealed class UpgradeSource : IDisposable
    {
        private readonly FixedArray<byte> _dta;
        internal readonly FolderDrumIndex Index;
        internal readonly Dictionary<string, DTAEntry> Nodes = new(StringComparer.Ordinal);

        internal UpgradeSource(string path)
        {
            var package = SupplementPackage.Open(path);
            try
            {
                if (package.Kind != SupplementSourceKind.Upgrades)
                    throw new InvalidDataException("Expected an upgrade package.");
                Index = new FolderDrumIndex(path, package);
                var bytes = package.DtaBytes;
                ValidateDelimiters(bytes);
                _dta = FixedArray<byte>.Alloc(Math.Max(3, bytes.Length));
                _dta.Span.Clear();
                bytes.AsSpan().CopyTo(_dta.Span);
                var text = YARGDTAReader.Create(_dta);
                YARGDTAReader.SkipWhitespace(ref text);
                while (YARGDTAReader.StartNode(ref text))
                {
                    var name = YARGDTAReader.GetNameOfNode(ref text, true);
                    if (Nodes.Count >= package.Definitions.Count || package.Definitions[Nodes.Count] != name)
                        throw new InvalidDataException("Package definitions differ from DTA.");
                    Nodes.Add(name, DTAEntry.Create(name, text));
                    YARGDTAReader.EndNode(ref text);
                }
                YARGDTAReader.SkipWhitespace(ref text);
                if (Nodes.Count != package.Definitions.Count || (!text.IsAtEnd() && text.Get() != 0))
                    throw new InvalidDataException("Invalid package DTA.");
            }
            catch
            {
                _dta?.Dispose();
                package.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            _dta.Dispose();
            Index.Package.Dispose();
        }

        internal static IEnumerable<UpgradeSource> Discover(IEnumerable<string> roots)
        {
            foreach (var root in roots.Where(r => !string.IsNullOrEmpty(r)).Distinct())
            {
                var directory = Path.Combine(root, "elite_drums");
                if (!Directory.Exists(directory)) continue;
                string[] paths;
                try { paths = Directory.GetFiles(directory, "*.yargup"); }
                catch (Exception ex)
                {
                    YargLogger.LogException(ex, $"Cannot check upgrades in {directory}");
                    continue;
                }
                foreach (var path in paths.OrderBy(p => p, StringComparer.Ordinal))
                {
                    UpgradeSource source;
                    try { source = new UpgradeSource(path); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        YargLogger.LogException(ex, $"Skipping invalid upgrade package {path}");
                        continue;
                    }
                    yield return source;
                }
            }
        }

        private static void ValidateDelimiters(byte[] bytes)
        {
            int depth = 0, braces = 0;
            byte quote = 0;
            bool comment = false, escape = false;
            foreach (byte c in bytes)
            {
                if (comment) { if (c == 10 || c == 13) comment = false; continue; }
                if (escape) { escape = false; continue; }
                if (quote != 0)
                {
                    if (c == 92) escape = true;
                    else if (c == quote) quote = 0;
                    continue;
                }
                if (braces > 0)
                {
                    if (c == '{') braces++;
                    else if (c == '}') braces--;
                    continue;
                }
                if (c == ';') comment = true;
                else if (c == 34 || c == 39) quote = c;
                else if (c == '{') braces++;
                else if (c == '(') depth++;
                else if (c == ')' && --depth < 0) throw new InvalidDataException("Unbalanced supplemental DTA.");
            }
            if (depth != 0 || braces != 0 || quote != 0) throw new InvalidDataException("Truncated supplemental DTA.");
        }
    }

    // Only the asset identity survives the scan. Never apply newly replaced data to an old score hash.
    internal sealed class PackageUpgrade : RBProUpgrade
    {
        private readonly string _asset;
        private readonly string _digest;
        public override DateTime LastWriteTime => _root.LastWriteTime;

        internal PackageUpgrade(string path, string asset, string digest) : base(new AbridgedFileInfo(path))
        {
            _asset = asset;
            _digest = digest;
        }

        internal void Serialize(Stream stream)
        {
            stream.Write(_root.FullName);
            stream.Write(_asset);
            stream.Write(_digest);
        }

        public override FixedArray<byte> LoadUpgradeMidi()
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(_root.FullName);
            var blob = zip.GetEntry("blobs/sha256/" + _digest) ?? throw new InvalidDataException($"Missing upgrade {_asset}");
            var bytes = SupplementPackage.ReadBounded(blob, SupplementPackage.MAX_ASSET_BYTES);
            if (SupplementPackage.Hash(bytes) != _digest) throw new InvalidDataException($"Invalid upgrade {_asset}");
            var data = FixedArray<byte>.Alloc(bytes.Length);
            bytes.AsSpan().CopyTo(data.Span);
            return data;
        }

        internal void Apply(SongChart chart, ParseSettings settings, MidiFile original)
        {
            using var data = LoadUpgradeMidi();
            using var stream = data.ToReferenceStream();
            var file = MidFileLoader.LoadMidiFile(stream);
            var track = file.Chunks.Skip(1).OfType<TrackChunk>().Single(t => t.GetTrackName() == "PART ELITE_DRUMS");
            var overlay = new MidiFile(original.Chunks[0], track) { TimeDivision = original.TimeDivision };
            var loader = MoonSongLoader.LoadMidi(settings, overlay);
            chart.ApplyEliteUpgrade(loader);
        }
    }
}
