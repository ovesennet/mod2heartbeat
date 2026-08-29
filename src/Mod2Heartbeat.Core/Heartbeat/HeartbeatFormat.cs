namespace Mod2Heartbeat.Core.Heartbeat;

/// <summary>
/// Layout of a Heartbeat Soundtracker song REU image, reverse engineered from the standalone
/// player source (Player Source Code/player.s and main.s) and verified against a song saved by
/// the editor. All values are REU addresses unless noted otherwise.
/// </summary>
public static class HeartbeatFormat
{
    public const string Signature = "Heartbeat Soundtracker Song v1.0";

    public const int BankSize = 0x10000;

    public const int SignatureAddress = 0x000000;
    public const int NotepadAddress = 0x000400;
    public const int NotepadSize = 0x0400;

    public const int SongDataAddress = 0x00E000;
    public const int SongDataSize = 0x2000;

    /// <summary>First REU bank that may hold sample data (banks 1-4 hold the patterns).</summary>
    public const int FirstSampleBank = 5;

    public const int MaxSampleBank = 0xFF;

    public const int MaxPatterns = 64;
    public const int MaxSampleSlots = 64;
    public const int MaxSequencerSteps = 256;

    public const int PatternRows = 64;
    public const int RowBytes = 64;
    public const int PatternBytes = PatternRows * RowBytes;

    public const int UltimateAudioChannels = 7;
    public const int SidCount = 8;

    // Offsets inside SONGDATA.
    public const int SequencerPatterns = 0x0000;
    public const int SequencerTranspose = 0x0100;
    public const int SequencerUltMutes = 0x0200;
    public const int SequencerSidMutes = 0x0300;
    public const int SidNames = 0x0400;
    public const int ChannelNames = 0x0480;
    public const int SidVolumes = 0x04E8;
    public const int SidTestNotes = 0x04F0;
    public const int SongTitle = 0x0500;
    public const int SongAuthor = 0x0520;
    public const int StartingTempo = 0x0540;
    public const int HardRestartTime = 0x0541;
    public const int SongPatternLength = 0x0547;
    public const int HardRestartSr = 0x0548;
    public const int HardRestartAd = 0x0549;
    public const int HardRestartGateOnTime = 0x054A;
    public const int HardRestartGateOnWave = 0x054B;
    public const int SidAddresses = 0x0550;
    public const int DateStrings = 0x0560;
    public const int SampleParams = 0x0800;
    public const int InstrumentParams = 0x1000;

    public const int SampleParamSize = 32;

    // Offsets inside a sample parameter slot.
    public const int SlotName = 0x00;
    public const int SlotVolume = 0x10;
    public const int SlotPan = 0x11;
    public const int SlotNotePitch = 0x12;
    public const int SlotFineTune = 0x13;
    public const int SlotPortamento = 0x14;
    public const int SlotReuBank = 0x15;
    public const int SlotLength = 0x16;
    public const int SlotLoopA = 0x19;
    public const int SlotLoopB = 0x1C;
    public const int SlotFlags = 0x1F;

    /// <summary>Note value of C-4, played back at exactly 44100 Hz.</summary>
    public const int NoteC4 = 0x26;

    public const int MinNote = 0x02;
    public const int MaxNote = 0x5F;

    public const int NoteEmpty = 0x00;
    public const int NoteOff = 0x01;

    /// <summary>Sample playback rate of a sample slot with note pitch 0 played at C-4.</summary>
    public const int NominalSampleRate = 44100;

    /// <summary>The player adds 9 to every note before looking up the frequency table.</summary>
    public const int NoteFrequencyBias = 9;

    /// <summary>Highest linear note index the frequency table supports (higher values fold octaves).</summary>
    public const int MaxLinearNote = 95;

    public const int MinBpm = 64;
    public const int MaxBpm = 319;

    // Track commands (written into a note column, the following byte is the parameter).
    public const int CmdPan = 0x80;
    public const int CmdBpmTempo = 0x81;
    public const int CmdSlideDown = 0x82;
    public const int CmdFineTune = 0x83;
    public const int CmdSidVolume = 0x84;
    public const int CmdPatternLength = 0x85;
    public const int CmdFilterCutoff = 0x86;
    public const int CmdPortamento = 0x87;
    public const int CmdSlideUp = 0x88;
    public const int CmdVolume = 0x89;
    public const int CmdKillExt = 0x8A;

    /// <summary>Byte offset of the note column of an Ultimate Audio channel inside a pattern row.</summary>
    public static int UltimateAudioColumn(int channel) => channel * 2;

    /// <summary>Byte offset of the note column of a SID voice inside a pattern row.</summary>
    public static int SidColumn(int sid, int voice) => 14 + (sid * 6) + (voice * 2);

    /// <summary>Byte offset of the command channel inside a pattern row.</summary>
    public const int CommandColumn = 62;

    /// <summary>REU address of pattern number 1..64.</summary>
    public static int PatternAddress(int patternNumber) => (patternNumber + 0x0F) * 0x1000;

    /// <summary>Sample slot flag byte.</summary>
    public enum SlotLoopMode
    {
        NoLoop = 0,
        Loop = 1,
        LoopWithRelease = 2,
        LoopRangeOneShot = 3,
    }

    public const int SlotFlagDrum = 0x80;
}
