using System.IO.Compression;
using YARG.Core.Song.Supplements;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using NUnit.Framework;
using YARG.Core.Extensions;
using YARG.Core.Song;
using YARG.Core.Song.Cache;

namespace YARG.Core.UnitTests.Scanning;

[TestFixture]
[NonParallelizable]
public sealed class SongUpdateRefreshTests
{
    private string _root = null!;
    private string _library = null!;
    private string _updateDta = null!;
    private string CachePath => Path.Combine(_root, "songcache.bin");

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "yarg-update-refresh-" + Guid.NewGuid().ToString("N"));
        _library = Path.Combine(_root, "library");
        string songs = Path.Combine(_library, "songs");
        Directory.CreateDirectory(songs);
        File.WriteAllText(Path.Combine(songs, "songs.dta"), Dta("first", "Base First") + Dta("second", "Base Second"));
        WriteSongFiles(songs, "first", 96);
        WriteSongFiles(songs, "second", 97);

        string updates = Path.Combine(_library, "package", "songs_updates");
        Directory.CreateDirectory(updates);
        _updateDta = Path.Combine(updates, RBCONEntry.SONGUPDATES_DTA);
        File.WriteAllText(_updateDta, Dta("first", "Before"));
        File.SetLastWriteTimeUtc(_updateDta, DateTime.UtcNow.AddMinutes(1));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    // Cover both editing an existing update and replacing it with an update for another song.
    // The first full refresh must apply the current DTA; subsequent scans must retain it.
    [TestCase("first")]
    [TestCase("second")]
    public void ChangedUpdateDtaIsAppliedOnFirstFullScan(string updatedSong)
    {
        Assert.That(ScanNames(false), Is.EquivalentTo(new[] { "Before", "Base Second" }));
        var changedTime = File.GetLastWriteTimeUtc(_updateDta).AddMinutes(1);
        File.WriteAllText(_updateDta, Dta(updatedSong, "After"));
        File.SetLastWriteTimeUtc(_updateDta, changedTime);

        var firstRefresh = ScanNames(false);
        var secondRefresh = ScanNames(false);
        var fromCache = ScanNames(true);
        var expected = updatedSong == "first"
            ? new[] { "After", "Base Second" }
            : new[] { "Base First", "After" };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(firstRefresh, Is.EquivalentTo(expected), "The changed update must not require a second refresh.");
            Assert.That(secondRefresh, Is.EquivalentTo(expected));
            Assert.That(fromCache, Is.EquivalentTo(expected));
        }
    }

    [Test]
    public void PackagedUpgradeFollowsConNodeAcrossRefreshReplacementAndRemoval()
    {
        SongEntry Scan(bool quick)
        {
            var cache = CacheHandler.RunScan(quick, CachePath, Path.Combine(_root, "badsongs.txt"),
                false, new() { _library });
            return cache.Entries.Values.SelectMany(entries => entries).Single(e => e.Name.ToString() == "Base Second");
        }

        var original = Scan(false).Hash;
        var folder = Directory.CreateDirectory(Path.Combine(_library, "elite_drums"));
        var path = Path.Combine(folder.FullName, "external.yargup");
        var main = File.ReadAllBytes(Path.Combine(_library, "songs", "second", "second.mid"));
        foreach (byte pitch in new byte[] { 76, 75 })
        {
            var midi = new MidiFile(new TrackChunk(), new TrackChunk(
                new SequenceTrackNameEvent("PART ELITE_DRUMS"),
                new NoteOnEvent((SevenBitNumber) pitch, (SevenBitNumber) 100) { DeltaTime = 480 },
                new NoteOffEvent((SevenBitNumber) pitch, (SevenBitNumber) 0) { DeltaTime = 120 }))
            {
                TimeDivision = new TicksPerQuarterNoteTimeDivision(480)
            };
            using var output = new MemoryStream();
            midi.Write(output);
            var bytes = output.ToArray();
            WriteUpgrade(path, bytes);
            var expected = HashWrapper.Hash(main.Concat(bytes).ToArray());
            foreach (bool quick in new[] { true, false, true })
            {
                var entry = Scan(quick);
                Assert.That(entry.Hash, Is.EqualTo(expected));
                Assert.That(entry.LoadChart()!.EliteDrums.IsEmpty, Is.False);
            }
        }

        File.Delete(path);
        Assert.That(Scan(true).Hash, Is.EqualTo(original));
    }

    private static void WriteUpgrade(string path, byte[] midi)
    {
        byte[] dta = System.Text.Encoding.UTF8.GetBytes("(second (elite_drums_author \"Test\"))\n");
        string digest = SupplementPackage.Hash(midi);
        var manifest = new
        {
            Format = "YARG supplementary source", Version = 1, Kind = "upgrades",
            DtaPath = "upgrades.dta", DtaSha256 = SupplementPackage.Hash(dta), DtaLength = dta.Length,
            Definitions = new[] { "second" },
            Assets = new[] { new { Path = "second_plus.mid", Sha256 = digest, Length = midi.Length } }
        };
        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        void Add(string name, byte[] data)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(data, 0, data.Length);
        }
        Add("manifest.json", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest));
        Add("sources/original.dta", dta);
        Add("blobs/sha256/" + digest, midi);
    }

    private string[] ScanNames(bool quick)
    {
        var cache = CacheHandler.RunScan(quick, CachePath, Path.Combine(_root, "badsongs.txt"),
            false, new() { _library });
        return cache.Entries.Values.SelectMany(entries => entries).Select(entry => entry.Name.ToString()).ToArray();
    }

    private static string Dta(string node, string title) => $$"""
        ({{node}}
          (name "{{title}}")
          (song_length 60000)
          (song
            (name "songs/{{node}}/{{node}}")
            (pans (0.0))
            (vols (0.0))
            (cores (0.0))
          )
        )

        """;

    private static void WriteSongFiles(string songs, string node, byte pitch)
    {
        string directory = Path.Combine(songs, node);
        Directory.CreateDirectory(directory);
        var midi = new MidiFile(new TrackChunk(), new TrackChunk(
            new SequenceTrackNameEvent("PART BASS"),
            new NoteOnEvent((SevenBitNumber) pitch, (SevenBitNumber) 100) { DeltaTime = 1 },
            new NoteOffEvent((SevenBitNumber) pitch, (SevenBitNumber) 0) { DeltaTime = 120 }))
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480)
        };
        string path = Path.Combine(directory, node + ".mid");
        midi.Write(path);
        // Keep the MIDI's normalized timestamp equal to its last-write time for cache reuse.
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        using var mogg = File.Create(Path.Combine(directory, node + ".mogg"));
        mogg.Write(RBCONEntry.UNENCRYPTED_MOGG, Endianness.Little);
    }
}
