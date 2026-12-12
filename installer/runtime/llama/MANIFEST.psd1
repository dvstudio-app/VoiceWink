@{
    # llama.cpp's `llama-server`, the local LLM engine behind AI enhancement "On this PC".
    # Shipped in every install (owner decision, 2026-09-24).
    #
    # NOT ONE BINARY. llama-server.exe is a 9 KB stub; the code is in the DLLs below. Import
    # closure (read from the PE import tables, 2026-09-29): llama-server.exe -> llama-server-impl
    # -> llama-common, mtmd, llama, ggml, ggml-base; ggml-base -> libomp. ggml-vulkan.dll (imports
    # vulkan-1.dll) and the fourteen ggml-cpu-<arch>.dll variants are loaded DYNAMICALLY: ggml
    # scores every ggml-cpu-*.dll in the exe directory and loads the best one for this CPU, and
    # falls back to the CPU backend when ggml-vulkan.dll cannot load. The zip's other tools
    # (llama-cli, llama-bench, llama-quantize, ggml-rpc, ...) are deliberately NOT shipped.
    #
    # ggml's backend loader searches the EXE DIRECTORY, the CURRENT DIRECTORY and
    # GGML_BACKEND_PATH for ggml-<name>*.dll (ggml/src/ggml-backend-reg.cpp:486-501 at this
    # tag), so the payload has its OWN directory - runtimes\win-x64\llama\ in the app output -
    # and never sits beside Whisper's ggml-*-whisper.dll natives in runtimes\win-x64\. The
    # directory also carries a copy of the pinned Vulkan loader and three VC++ runtime DLLs
    # (msvcp140, vcruntime140, vcruntime140_1: the closure's imports; libomp replaces vcomp140),
    # because a child resolves its imports from ITS OWN directory first.
    #
    # Every file below is upstream-UNSIGNED; vpk signs them at pack time (Kind 'Ours' in
    # scripts/check-pack-signatures.ps1), so the pre-pack gate requires NotSigned sources and
    # the runtime spawn gate accepts the pinned hash (dev/CI) OR a DV Studio signature (release)
    # per file - the hash-or-signature rule.
    #
    # The native ARM64 build of this same release is a second payload with its own manifest,
    # installer/runtime/llama-arm64/MANIFEST.psd1 - Build and Commit there must equal these
    # (scripts/check-publish-payload.ps1 fails a release where they differ), so bump both together.
    #
    # Consumers (update ALL together when bumping):
    #   scripts/check-vcredist-payload.ps1 step 4c   (pre-pack: exact file set, hashes, NotSigned)
    #   scripts/check-pack-signatures.ps1            (post-pack: one Ours row per file; the runtime-provenance
    #                                                leg runs the app's spawn gate over the signed directory)
    #   scripts/check-llama-server-spawn.ps1         (CI: the staged set runs, build number)
    #   scripts/check-publish-payload.ps1            (THIRD-PARTY-NOTICES names this Build)
    #   src/VoiceWink/Services/AIEnhancement/LocalEngine/LlamaServerPayload.cs
    #                                                (the runtime spawn gate's pins; parity-tested against this file)
    #
    # BUMP PROCEDURE: download the new release's win-vulkan-x64 zip from the upstream release
    # page, verify its SHA-256 against GitHub's own asset digest, extract exactly the files
    # listed here (re-run the import-closure read if upstream adds a dependency), copy LICENSE
    # from the tag and LICENSE-LLVM-OpenMP from the zip (saved as LICENSE-LLVM-OpenMP.txt: the public-snapshot publisher classifies files by extension), re-hash, update Build/Commit/SourceArchive*
    # and every Sha256 below, update the consumers above, and re-validate the GPU self-test
    # threshold and the local-AI bench on the
    # new build - numerics change between builds.
    Build = 'b12977'
    Commit = '1579b0254'
    SourceArchive = 'https://github.com/ggml-org/llama.cpp/releases/download/b12977/llama-b12977-bin-win-vulkan-x64.zip'
    SourceArchiveSha256 = '7eb25d19b6279242eadcd6bca45a1ffb2660b7de7fe074014ae6e2dc739c511f'
    Machine = '0x8664'
    ExeName = 'llama-server.exe'
    Files = @(
        @{ Name = 'ggml-base.dll'; Sha256 = '1197154fccbceb288ef002e27b5901b034c9c3cb2ce488e125ba26599aae6636' }
        @{ Name = 'ggml-cpu-alderlake.dll'; Sha256 = '7ef39a22a0afd0fe531dd4c6110071953ed998d3fe418dea71b9df116f30a0b2' }
        @{ Name = 'ggml-cpu-cannonlake.dll'; Sha256 = '15d6747836c5a9efec9b44c0c1490168ba4b84435742113d29d1d9bbf025078d' }
        @{ Name = 'ggml-cpu-cascadelake.dll'; Sha256 = 'c07a54dd7ab4b7e6c153d0b1b7b7e12e313fc5c58d6ba025b75f3331b5df1351' }
        @{ Name = 'ggml-cpu-cooperlake.dll'; Sha256 = 'a4782c6c7084a870caa0045f0003e4979faf3dac4997f0bfb83d6887a8f15725' }
        @{ Name = 'ggml-cpu-haswell.dll'; Sha256 = 'db1acde936203c8ab302ec6d1447eb6563bef85fe85bcb54c3962e962b8b3f48' }
        @{ Name = 'ggml-cpu-icelake.dll'; Sha256 = '29c39694f37e38a8722f4e9ccd3ebd5e914050ca6f882e2fb5e517fb6505d02c' }
        @{ Name = 'ggml-cpu-ivybridge.dll'; Sha256 = '61bd1b00b6e21ee4b455ca69050869d4e7ea981beafed1905bef3c10fb1e4016' }
        @{ Name = 'ggml-cpu-piledriver.dll'; Sha256 = 'bd1d4efe1f27aec228465384efdc703cf6f4256be362c9710bf2e084de0e5832' }
        @{ Name = 'ggml-cpu-sandybridge.dll'; Sha256 = '12954e62ccc62a928b0d09877fa2376c0a45cfed1efbd79beaaf3a865c687783' }
        @{ Name = 'ggml-cpu-sapphirerapids.dll'; Sha256 = '7899b35b868773201bf3bab6cc3f14213e63fe38c00d0000a6c9b4bc7d383ced' }
        @{ Name = 'ggml-cpu-skylakex.dll'; Sha256 = '1dcfedb4e2890e0951da82019014d974a4f519482cc8b81acf23949bcda6ae2a' }
        @{ Name = 'ggml-cpu-sse42.dll'; Sha256 = '6f5af0fe89ab331889f13ff89a42edc254fe7ac5f9d06d26b9a53c205bc87549' }
        @{ Name = 'ggml-cpu-x64.dll'; Sha256 = '781d113b75a4c09ae71fbca659fd34122b4eb350ca5df6cc257f007f80c3a9ee' }
        @{ Name = 'ggml-cpu-zen4.dll'; Sha256 = 'cbbb082f2d19b914915f63805909d16861f3669eaec2f9e322900bd60ae37b05' }
        @{ Name = 'ggml-vulkan.dll'; Sha256 = '398af643eab9cb68af95963c3f35852cd36f1a2f78ab6f05f9f0055029ded7cd' }
        @{ Name = 'ggml.dll'; Sha256 = '8d9e6adfdc1487c62e729402cf6f4647f2a6adf323f7fd96aaf77ff3a2b2112e' }
        @{ Name = 'libomp.dll'; Sha256 = '1e4222f195d84e7355109d778e751dfe3c085e42c947f7fe3d7853181329dd40' }
        @{ Name = 'llama-common.dll'; Sha256 = '8180d5945d2c9aae9ec5b4bedede7611dce94dfcc90d9685e5f4057c3fc562c2' }
        @{ Name = 'llama-server-impl.dll'; Sha256 = 'fd7c81480923c46db32404818229bf215fb0d98f3e074f9fa7c767d49d896cb4' }
        @{ Name = 'llama-server.exe'; Sha256 = '7398415776427543d9c123a8473f20890f310d72cf6cc7500cf54266c6558ff6' }
        @{ Name = 'llama.dll'; Sha256 = 'cb05b45b711db2a108badc576c64f27252e4ad8d570c5f83487c6728f3a18a8d' }
        @{ Name = 'mtmd.dll'; Sha256 = '49594a8cffb786df783f0a563cadc372ce015c12bdfd649567c9b39744cd1473' }
    )
    # The three VC++ runtime DLLs copied into the same directory, by name - their bytes and
    # hashes are governed by installer/runtime/vcredist/MANIFEST.psd1, not restated here.
    VcRuntimeDlls = @('msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll')
}
