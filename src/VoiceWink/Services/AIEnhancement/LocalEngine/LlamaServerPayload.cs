using System.Runtime.InteropServices;

namespace VoiceWink.Services.AIEnhancement.LocalEngine;

/// <summary>
/// One bundled llama-server payload: where it sits under the app, and every PE in it with its
/// SHA-256, split by how each file is trusted. Two exist (<see cref="LlamaServerPayload.X64"/>,
/// <see cref="LlamaServerPayload.Arm64"/>); nothing is shared between them, so a directory is only
/// ever checked against its own pins.
/// </summary>
/// <param name="Name">For logs and the probe: <c>x64</c> / <c>arm64</c>.</param>
/// <param name="RelativeDirectory">Relative to the app's base directory. Its OWN directory: ggml's
/// backend loader maps every <c>ggml-*.dll</c> in the exe directory and the current directory.</param>
/// <param name="PeMachine">The PE machine every file in this set must carry (0x8664 / 0xAA64).
/// Checked by the gate independently of hash and signature: our signature says who shipped a
/// file, not that it is the right architecture - a signed x64 DLL under an ARM64 name would pass
/// the signature branch and the ARM64 child could not load it.</param>
/// <param name="SignedAtPack">Upstream-unsigned PEs that vpk signs at pack time: trusted by the
/// pinned hash (dev and CI builds) OR a DV Studio signature (a signed release).</param>
/// <param name="PinnedCopies">Vendor-signed copies vpk leaves byte-identical: trusted by the
/// pinned hash ONLY, in every build.</param>
internal sealed record LlamaPayloadSet(
    string Name,
    string RelativeDirectory,
    ushort PeMachine,
    IReadOnlyDictionary<string, string> SignedAtPack,
    IReadOnlyDictionary<string, string> PinnedCopies)
{
    internal string DirectoryFor(string appBaseDirectory) => Path.Combine(appBaseDirectory, RelativeDirectory);

    /// <summary>
    /// What a stored first-use GPU verdict is keyed on, beside the display driver and the model. A
    /// verdict is about ONE payload's GPU backend: the x64 set computes through Vulkan, the ARM64
    /// set through OpenCL, and the same PC can fail one and pass the other (measured: an Adreno
    /// X1-85 returns wrong text through the emulated Vulkan build and correct text through the
    /// native OpenCL one). So a verdict recorded by one set is never read by the other. The x64
    /// value is the bare build, unchanged from before the second set existed.
    /// </summary>
    internal string VerdictBuild => ReferenceEquals(this, LlamaServerPayload.X64)
        ? LlamaServerPayload.Build
        : LlamaServerPayload.Build + "-" + Name;
}

/// <summary>
/// LAI-2: the bundled llama-server payload as compile-time data — the directory, the pinned build,
/// and every PE in it with its SHA-256. The spawn gate reads this; the pack gates read
/// <c>installer/runtime/llama/MANIFEST.psd1</c>. <c>LlamaServerPayloadTests</c> reads that manifest
/// (and the vcredist and Vulkan-loader manifests for the copies) and asserts the same names and
/// hashes, so the runtime gate and the release gates can never disagree about the file set — the
/// disagreement TRN-34 and TRN-56 each shipped once.
///
/// <para><b>LAI-10: two payloads, chosen by the OS architecture and the processor.</b> The app is x64 and runs
/// emulated on an ARM64 PC; an x64 process may start an ARM64 child, and the native ARM64 build of
/// the same llama.cpp release does a long cleanup 3–5× faster there than the emulated x64 one
/// (owner measurement, Snapdragon X Elite: 8.3 s against 31 s, 17 s against 81 s cold).
/// <see cref="Current"/> is the ONE selection, made once per process: the ARM64 set where the OS
/// is ARM64 AND the processor has the instructions that build requires (<see cref="LlamaArm64Cpu"/>
/// - an older ARM64 PC keeps the emulated x64 set, which works there). There is no fallback from
/// one set to the other afterwards: a missing or damaged ARM64 directory on a PC that selected it
/// is refused by the spawn gate like any other damaged payload, never silently replaced by the
/// slow one.</para>
/// </summary>
internal static class LlamaServerPayload
{
    /// <summary>The upstream build tag; also what <c>--version</c> prints as <c>build 12977</c>.</summary>
    internal const string Build = "b12977";

    internal const string ExeName = "llama-server.exe";

    private static readonly Lazy<LlamaPayloadSet> CurrentSet = new(() =>
    {
        var os = RuntimeInformation.OSArchitecture;
        return ForOs(os, os == Architecture.Arm64 && LlamaArm64Cpu.SupportsNativePayload(LlamaArm64Cpu.ReadIsar1()));
    });

    /// <summary>The payload this PC runs, decided once per process so the directory, the gate's
    /// pins and the verdict key can never come from two different answers.</summary>
    internal static LlamaPayloadSet Current => CurrentSet.Value;

    /// <summary>The ARM64 set only on an ARM64 OS whose processor can run it; the x64 set
    /// everywhere else. An emulated x64 process is told the OS's true architecture (.NET 7+;
    /// measured on the owner's Snapdragon laptop for the MAPI guard, which reads the same
    /// property).</summary>
    internal static LlamaPayloadSet ForOs(Architecture osArchitecture, bool nativeArm64Supported)
        => osArchitecture == Architecture.Arm64 && nativeArm64Supported ? Arm64 : X64;

    /// <summary>The x64 payload (upstream <c>win-vulkan-x64</c>): CPU variants plus the Vulkan
    /// backend, the Vulkan loader copy and three VC++ DLLs. Pinned in
    /// <c>installer/runtime/llama/MANIFEST.psd1</c>.</summary>
    internal static readonly LlamaPayloadSet X64 = new(
        "x64",
        Path.Combine("runtimes", "win-x64", "llama"),
        0x8664,
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ggml-base.dll"] = "1197154fccbceb288ef002e27b5901b034c9c3cb2ce488e125ba26599aae6636",
            ["ggml-cpu-alderlake.dll"] = "7ef39a22a0afd0fe531dd4c6110071953ed998d3fe418dea71b9df116f30a0b2",
            ["ggml-cpu-cannonlake.dll"] = "15d6747836c5a9efec9b44c0c1490168ba4b84435742113d29d1d9bbf025078d",
            ["ggml-cpu-cascadelake.dll"] = "c07a54dd7ab4b7e6c153d0b1b7b7e12e313fc5c58d6ba025b75f3331b5df1351",
            ["ggml-cpu-cooperlake.dll"] = "a4782c6c7084a870caa0045f0003e4979faf3dac4997f0bfb83d6887a8f15725",
            ["ggml-cpu-haswell.dll"] = "db1acde936203c8ab302ec6d1447eb6563bef85fe85bcb54c3962e962b8b3f48",
            ["ggml-cpu-icelake.dll"] = "29c39694f37e38a8722f4e9ccd3ebd5e914050ca6f882e2fb5e517fb6505d02c",
            ["ggml-cpu-ivybridge.dll"] = "61bd1b00b6e21ee4b455ca69050869d4e7ea981beafed1905bef3c10fb1e4016",
            ["ggml-cpu-piledriver.dll"] = "bd1d4efe1f27aec228465384efdc703cf6f4256be362c9710bf2e084de0e5832",
            ["ggml-cpu-sandybridge.dll"] = "12954e62ccc62a928b0d09877fa2376c0a45cfed1efbd79beaaf3a865c687783",
            ["ggml-cpu-sapphirerapids.dll"] = "7899b35b868773201bf3bab6cc3f14213e63fe38c00d0000a6c9b4bc7d383ced",
            ["ggml-cpu-skylakex.dll"] = "1dcfedb4e2890e0951da82019014d974a4f519482cc8b81acf23949bcda6ae2a",
            ["ggml-cpu-sse42.dll"] = "6f5af0fe89ab331889f13ff89a42edc254fe7ac5f9d06d26b9a53c205bc87549",
            ["ggml-cpu-x64.dll"] = "781d113b75a4c09ae71fbca659fd34122b4eb350ca5df6cc257f007f80c3a9ee",
            ["ggml-cpu-zen4.dll"] = "cbbb082f2d19b914915f63805909d16861f3669eaec2f9e322900bd60ae37b05",
            ["ggml-vulkan.dll"] = "398af643eab9cb68af95963c3f35852cd36f1a2f78ab6f05f9f0055029ded7cd",
            ["ggml.dll"] = "8d9e6adfdc1487c62e729402cf6f4647f2a6adf323f7fd96aaf77ff3a2b2112e",
            ["libomp.dll"] = "1e4222f195d84e7355109d778e751dfe3c085e42c947f7fe3d7853181329dd40",
            ["llama-common.dll"] = "8180d5945d2c9aae9ec5b4bedede7611dce94dfcc90d9685e5f4057c3fc562c2",
            ["llama-server-impl.dll"] = "fd7c81480923c46db32404818229bf215fb0d98f3e074f9fa7c767d49d896cb4",
            ["llama-server.exe"] = "7398415776427543d9c123a8473f20890f310d72cf6cc7500cf54266c6558ff6",
            ["llama.dll"] = "cb05b45b711db2a108badc576c64f27252e4ad8d570c5f83487c6728f3a18a8d",
            ["mtmd.dll"] = "49594a8cffb786df783f0a563cadc372ce015c12bdfd649567c9b39744cd1473",
        },
        // Vendor-signed copies vpk leaves byte-identical (measured, release run 33588250383): the
        // Vulkan loader (installer/runtime/vulkan-loader/MANIFEST.psd1) and the three VC++ DLLs
        // the closure imports (installer/runtime/vcredist/MANIFEST.psd1).
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["vulkan-1.dll"] = "cd862090370454630b31b174e3d4eb474fda38ea034998d1fe1767b0c99a8696",
            ["msvcp140.dll"] = "0f885b509a685d2bbfa652fed26b5fb31d88fbdab0a978c641d1c7b8aa460aa9",
            ["vcruntime140.dll"] = "d5e4d9a3e835fa679450145d6a7d94e36573a509317111904d9b3712c30d9066",
            ["vcruntime140_1.dll"] = "1f2d41c4aa5db0bc33ebf7b66d72943a817d7ce6cbe880502a9403823633093f",
        });

    /// <summary>The native ARM64 payload (upstream <c>win-opencl-adreno-arm64</c>, the same
    /// build): one CPU backend plus the OpenCL GPU backend, and ARM64 copies of the two VC++ DLLs
    /// its closure imports. No Vulkan loader — this build has no Vulkan backend. Pinned in
    /// <c>installer/runtime/llama-arm64/MANIFEST.psd1</c> and
    /// <c>installer/runtime/vcredist-arm64/MANIFEST.psd1</c>.</summary>
    internal static readonly LlamaPayloadSet Arm64 = new(
        "arm64",
        Path.Combine("runtimes", "win-arm64", "llama"),
        0xAA64,
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ggml-base.dll"] = "993488eee20e7b2b2e68ceabce59ec8e620b0f3ec27d45d2a1f455f1f37cf6de",
            ["ggml-cpu.dll"] = "72b333b235fc5a0f5fe6b1615242375ce426232dd6ded18c7eb7cb0938b7341f",
            ["ggml-opencl.dll"] = "07c015dd7d7db94fadb345ee4ff28c15bbf864f6e0e9569462e4ee8b36e408c6",
            ["ggml.dll"] = "d6866452d5334d0aba8310831c72a07a163220b1dddeed96eef8d1600a33a173",
            ["libomp.dll"] = "190b39fe8c05d985b1dce3fd01f35ce1327954562c4e128b1d107e5033f83d61",
            ["llama-common.dll"] = "699661eb604716e29dda3298d1777c46c71f01556de5e136def8b754ed20c9ca",
            ["llama-server-impl.dll"] = "ab18727ac58bd87a387bbbf58e908365814058542506488813f59eb7c478f211",
            ["llama-server.exe"] = "b02c17115ebf56512beb4ae72e88e5580dca652fd813bffa116156c92eb62a8c",
            ["llama.dll"] = "4a94c16fa9b4fe481daed9181ce2c9df4bdba2db4e2b82257b93ac2823610039",
            ["mtmd.dll"] = "a204db52dfccbd94a1cc90cbabeb2f19b9d2fce7a413900245aa9f201f0186d2",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["msvcp140.dll"] = "045faeab0b5710816ae160ea20dae8495ffc11bb51feca15d22aaf7ff3752cb3",
            ["vcruntime140.dll"] = "d8a8513921544569837e400d37cc71302819967ae6defa932266a7ecb41dbaf9",
        });
}
