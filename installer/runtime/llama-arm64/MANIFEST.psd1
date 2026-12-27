@{
    # llama.cpp's `llama-server` for ARM64 Windows: the NATIVE build of the same release the x64
    # payload pins (installer/runtime/llama/MANIFEST.psd1), started as a child by the x64 app when
    # the OS is ARM64. An x64 process may create an ARM64 child; the emulated x64 payload is
    # correct there but 3-5x slower (measured on a Snapdragon X Elite laptop, 2026-09-30).
    #
    # The archive is upstream's OpenCL build: the nine files of the CPU-only ARM64 archive
    # (byte-identical, compared file by file) plus ggml-opencl.dll, so the child has a CPU backend
    # AND a GPU backend and the app's per-PC first-use check decides between them. Import closure
    # (read from the PE import tables, 2026-09-30): llama-server.exe -> llama-server-impl ->
    # llama-common, mtmd, llama, ggml, ggml-base; ggml-base -> libomp. ggml-cpu.dll and
    # ggml-opencl.dll are loaded DYNAMICALLY by ggml from the exe directory; ggml-opencl.dll
    # imports the system's OpenCL.dll (the graphics driver's loader) and ggml falls back to the
    # CPU backend when it cannot load. One ggml-cpu.dll: no per-CPU variants on ARM64. The zip's
    # other tools are deliberately NOT shipped.
    #
    # Its OWN directory - runtimes\win-arm64\llama\ in the app output - for the x64 payload's
    # reason (ggml maps every ggml-*.dll in the exe directory), and with ARM64 copies of the two
    # VC++ runtime DLLs the closure imports (msvcp140, vcruntime140; ARM64 has no vcruntime140_1).
    # No Vulkan loader: this build has no Vulkan backend.
    #
    # Every file below is upstream-UNSIGNED; vpk signs them at pack time, so the pre-pack gate
    # requires NotSigned sources and the runtime spawn gate accepts the pinned hash OR a DV Studio
    # signature per file - the x64 payload's hash-or-signature rule.
    #
    # Consumers: the x64 manifest's list, each reading this file for the ARM64 directory -
    #   scripts/check-vcredist-payload.ps1 step 4d, scripts/check-pack-signatures.ps1,
    #   scripts/check-llama-server-spawn.ps1, scripts/check-publish-payload.ps1 (Build and Commit equality),
    #   src/VoiceWink/Services/AIEnhancement/LocalEngine/LlamaServerPayload.cs (the Arm64 set).
    #
    # BUMP PROCEDURE: bump TOGETHER with the x64 manifest (Build and Commit must be equal - one
    # notices entry covers both). Download the release's win-opencl-adreno-arm64 zip, verify its
    # SHA-256 against GitHub's asset digest, extract exactly the files listed here, re-hash,
    # update SourceArchive* and every Sha256 below plus LlamaServerPayload.cs, then run
    # tools/llama-server-probe on an ARM64 PC in both modes - no hosted CI runner executes ARM64.
    Build = 'b12977'
    Commit = '1579b0254'
    SourceArchive = 'https://github.com/ggml-org/llama.cpp/releases/download/b12977/llama-b12977-bin-win-opencl-adreno-arm64.zip'
    SourceArchiveSha256 = '10087b29ce4b7ea665cc3f4e2f869c5d27cbb5f88a2969e9fd5899d4ad420257'
    Machine = '0xAA64'
    ExeName = 'llama-server.exe'
    HasVulkanLoader = $false
    Files = @(
        @{ Name = 'ggml-base.dll'; Sha256 = '993488eee20e7b2b2e68ceabce59ec8e620b0f3ec27d45d2a1f455f1f37cf6de' }
        @{ Name = 'ggml-cpu.dll'; Sha256 = '72b333b235fc5a0f5fe6b1615242375ce426232dd6ded18c7eb7cb0938b7341f' }
        @{ Name = 'ggml-opencl.dll'; Sha256 = '07c015dd7d7db94fadb345ee4ff28c15bbf864f6e0e9569462e4ee8b36e408c6' }
        @{ Name = 'ggml.dll'; Sha256 = 'd6866452d5334d0aba8310831c72a07a163220b1dddeed96eef8d1600a33a173' }
        @{ Name = 'libomp.dll'; Sha256 = '190b39fe8c05d985b1dce3fd01f35ce1327954562c4e128b1d107e5033f83d61' }
        @{ Name = 'llama-common.dll'; Sha256 = '699661eb604716e29dda3298d1777c46c71f01556de5e136def8b754ed20c9ca' }
        @{ Name = 'llama-server-impl.dll'; Sha256 = 'ab18727ac58bd87a387bbbf58e908365814058542506488813f59eb7c478f211' }
        @{ Name = 'llama-server.exe'; Sha256 = 'b02c17115ebf56512beb4ae72e88e5580dca652fd813bffa116156c92eb62a8c' }
        @{ Name = 'llama.dll'; Sha256 = '4a94c16fa9b4fe481daed9181ce2c9df4bdba2db4e2b82257b93ac2823610039' }
        @{ Name = 'mtmd.dll'; Sha256 = 'a204db52dfccbd94a1cc90cbabeb2f19b9d2fce7a413900245aa9f201f0186d2' }
    )
    # The two ARM64 VC++ runtime DLLs copied into the same directory, by name - their bytes and
    # hashes are governed by installer/runtime/vcredist-arm64/MANIFEST.psd1, not restated here.
    VcRuntimeDlls = @('msvcp140.dll', 'vcruntime140.dll')
}
