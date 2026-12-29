using System.Linq;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using NUnit.Framework;
using YARG.Core.Chart;

namespace YARG.Core.UnitTests.Chart;

public class EliteDrumPlaybackTests
{
    private static MidiFile Midi(params TrackChunk[] tracks) => new MidiFile(
        new[] { new TrackChunk(new SetTempoEvent(500000)) }.Concat(tracks).ToArray())
    {
        TimeDivision = new TicksPerQuarterNoteTimeDivision(480)
    };

    private static TrackChunk Track(string name, params (int tick, int pitch, int velocity)[] gems)
    {
        var track = new TrackChunk(new SequenceTrackNameEvent(name));
        int previous = 0;
        foreach (var group in gems.GroupBy(g => g.tick))
        {
            foreach (var gem in group)
            {
                track.Events.Add(new NoteOnEvent((SevenBitNumber) gem.pitch, (SevenBitNumber) gem.velocity)
                    { DeltaTime = group.Key - previous });
                previous = group.Key;
            }
            foreach (var gem in group)
            {
                track.Events.Add(new NoteOffEvent((SevenBitNumber) gem.pitch, (SevenBitNumber) 0)
                    { DeltaTime = group.Key + 60 - previous });
                previous = group.Key + 60;
            }
        }
        return track;
    }

    [TestCase(76, 78, FourLaneDrumPad.YellowCymbal, FourLaneDrumPad.YellowDrum)]
    [TestCase(81, 79, FourLaneDrumPad.BlueCymbal, FourLaneDrumPad.BlueDrum)]
    [TestCase(82, 80, FourLaneDrumPad.GreenCymbal, FourLaneDrumPad.GreenDrum)]
    public void EliteKeepsSameColorTomAndCymbal(int cymbal, int tom, FourLaneDrumPad cymbalPad, FourLaneDrumPad tomPad)
    {
        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, Midi(
            Track("PART ELITE_DRUMS", (120, 72, 1), (120, 74, 100), (120, cymbal, 100), (120, tom, 1))));
        var chord = chart.CreateDrumPlayback(Instrument.ProDrums, Difficulty.Expert, GameMode.EliteDrums).Notes.Single();
        var pads = chord.ChildNotes.Prepend(chord).ToDictionary(n => (FourLaneDrumPad) n.Pad);
        Assert.That(pads.Keys, Is.EquivalentTo(new[] { FourLaneDrumPad.Kick, cymbalPad, tomPad }));
        Assert.That(pads[tomPad].IsGhost, Is.True);
        Assert.That(pads[tomPad].Stem, Is.EqualTo(DrumStem.Toms));
        if (cymbalPad == FourLaneDrumPad.YellowCymbal)
            Assert.That(pads[cymbalPad].OpenHiHat, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void UsesEliteTimingAndChordsWithoutOverlayMarkers(bool folderUpgrade)
    {
        var drums = Track("PART DRUMS", (120, 96, 100), (280, 100, 100), (480, 99, 100), (720, 97, 100));
        var elite = Track("PART ELITE_DRUMS", (280, 74, 100), (280, 80, 100), (480, 75, 1), (480, 81, 100));
        var settings = ParseSettings.Default_Midi;
        var chart = SongChart.FromMidi(settings, folderUpgrade ? Midi(drums) : Midi(drums, elite));
        if (folderUpgrade)
            chart.ApplyEliteUpgrade(MoonSongLoader.LoadMidi(settings, Midi(elite)));

        var result = chart.CreateDrumPlayback(Instrument.ProDrums, Difficulty.Expert, GameMode.EliteDrums);
        Assert.That(result.Notes.Select(n => n.Tick), Is.EqualTo(new uint[] { 280, 480 }));
        Assert.That(result.Notes[0].ChildNotes.Prepend(result.Notes[0]).Select(n => (FourLaneDrumPad) n.Pad),
            Is.EquivalentTo(new[] { FourLaneDrumPad.Kick, FourLaneDrumPad.GreenDrum }));
        Assert.That(result.Notes[1].ChildNotes.Prepend(result.Notes[1]).Single(n => n.Pad == (int) FourLaneDrumPad.RedDrum).IsGhost, Is.True);

        var native = chart.CreateDrumPlayback(Instrument.ProDrums, Difficulty.Expert, GameMode.FourLaneDrums);
        Assert.That(native.Notes.Select(n => n.Tick), Is.EqualTo(new uint[] { 120, 280, 480, 720 }));
    }

    [Test]
    public void KeepsCrashMappingAndUsesPedalsOnlyForHatStateAndSustains()
    {
        var chart = SongChart.FromMidi(ParseSettings.Default_Midi, Midi(
            Track("PART DRUMS", (120, 96, 100), (240, 85, 100)),
            Track("PART ELITE_DRUMS", (120, 76, 100), (360, 72, 100),
                (600, 72, 1), (600, 76, 100), (840, 77, 100), (1080, 82, 100),
                (1320, 77, 100), (1320, 82, 100), (1560, 76, 100), (1560, 88, 100))));

        var notes = chart.CreateDrumPlayback(Instrument.ProDrums, Difficulty.Expert, GameMode.EliteDrums).Notes;
        Assert.That(notes.Select(n => n.Tick), Is.EqualTo(new uint[] { 120, 600, 840, 1080, 1320, 1560 }));
        Assert.That(notes[0].OpenHiHat, Is.True);
        Assert.That(notes[0].HiHatSustain?.EndTick, Is.EqualTo(360));
        Assert.That(notes[1].OpenHiHat, Is.False);
        Assert.That(notes[2].Pad, Is.EqualTo((int) FourLaneDrumPad.GreenCymbal));
        Assert.That(notes[3].Pad, Is.EqualTo((int) FourLaneDrumPad.GreenCymbal));
        Assert.That(notes[4].ChildNotes.Prepend(notes[4]).Select(n => (FourLaneDrumPad) n.Pad),
            Is.EquivalentTo(new[] { FourLaneDrumPad.BlueCymbal, FourLaneDrumPad.GreenCymbal }));
        Assert.That(notes[5].OpenHiHat, Is.Null);

        var hard = chart.CreateDrumPlayback(Instrument.ProDrums, Difficulty.Hard, GameMode.EliteDrums);
        Assert.That(hard.Notes.Single().Tick, Is.EqualTo(240));
    }
}
