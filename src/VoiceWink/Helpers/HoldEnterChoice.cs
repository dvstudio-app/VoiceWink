namespace VoiceWink.Helpers;

/// <summary>ONB-18: which of setup's two hold options its hotkey step selects first.</summary>
internal static class HoldEnterChoice
{
    /// <summary>The stored choice; else off on a first setup and the built-in default on a relaunch, so an existing install keeps what it runs on.</summary>
    internal static bool Initial(bool? stored, bool firstSetup, bool builtInDefault)
        => stored ?? (!firstSetup && builtInDefault);
}
