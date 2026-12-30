# Optional components

[Back to LocalDesk](../README.md)

A standard chat can use a model server you already operate. The specialised presets expect specific filenames and runtime builds. Check the model licence, hardware requirements and integrity of each package before installing it.

## Runtime paths

The app prefers a `runtime` folder beside the executable for its packaged helpers. Otherwise it uses `LOCALDESK_RUNTIME` or `%LOCALAPPDATA%\LocalDesk\runtime`. The other overrides below accept absolute paths. Set them in the shell that launches LocalDesk, or use your own Windows environment variables. Relative values fall back to the default.

| Environment variable | Default under `%LOCALAPPDATA%\LocalDesk` | Role |
| --- | --- | --- |
| `LOCALDESK_RUNTIME` | `runtime` | Optional CLI and specialist tools, including `cline.exe` |
| `LOCALDESK_MODELS` | `models` | Preset subfolders including `Glimmer-1.5`, `Glimmer-Ora`, `Glimmer-Basalt` and `Qwen4-Basalt` |
| `LOCALDESK_QWEN4_HOME` | `model-downloads` | Split GGUF files and the llama.cpp runtime for the preview preset |
| `LOCALDESK_QWEN4_CUDA_HOME` | `qwen4-basalt-upstream-preview` | The portable CUDA runtime used by the Qwen4 Basalt preset |
| `LOCALDESK_BASALT_HOME` | `basalt-v0.12.0-windows-x64` | Basalt installation with its bin and Python folders |
| `LOCALDESK_BASALT_LEGACY` | `basalt-0.6.0` | Legacy runtime lookup |
| `LOCALDESK_NANO_HOME` | `nano` | Nano model and runner |
| `LOCALDESK_COMFY_HOME` | `ComfyUI` | ComfyUI installation for optional image workflows |
| `LOCALDESK_GPU_LOCK` | Unset | Existing lock file from another workload. The fast Qwen4 check defers when the file exists. |

For a custom installation, for example, set the runtime path before starting the process.

~~~powershell
$env:LOCALDESK_RUNTIME = 'C:\Tools\LocalDesk\runtime'
.\artifacts\native\LocalDesk.exe
~~~

Setting a path does not install a tool or change its expected hash. See [LocalAssets.cs](../LocalAssets.cs) and the individual preset source for the layout and checks.

## Project tools

- The Cline adapter expects a compatible Windows CLI at `runtime\cline.exe` with ACP support. It is an external process. Only use tools and repositories you trust. Inspect build and test commands on a copy first.
- The Pi adapter in [PiProject.cs](../PiProject.cs) expects Node.js in Program Files and Pi Agent Core from the Pi 1.10.0 installation under `%USERPROFILE%\.pi\agent\install\releases\1.10.0\node_modules`.
- Compiler checks use Roslyn from the SDK and the pinned xUnit reference assemblies. Reference validation does not execute generated test code. Separate build or test actions can run code.
- OCR, voice, image and browser features need their respective tools. Browser actions and model connections may make network requests. Inspect the destination before sending sensitive content.

## Phone companion

The desktop project embeds the web client in [Phone](../Phone). The iPhone panel configures the companion connection. Review the pairing and network settings on both devices. Do not share a pairing address or QR code.

The optional native wrapper is a separate **2.2.1** component. Its [source](../ios) includes Objective-C, declarations for platform APIs, icons and a Python build script. From this checkout, supply the paths to compatible Clang and ld64.lld executables.

~~~powershell
py -3 .\ios\build.py .\artifacts\ios-objects .\artifacts\ios C:\Tools\clang.exe C:\Tools\ld64.lld.exe
~~~

This creates an unsigned archive for arm64. For an optional local desktop build that offers the wrapper, place your own built archive at `Phone\LocalDesk.ipa` before publishing. Without the archive, the web resources remain available. No signing certificates or provisioning profiles are included. The iOS wrapper and physical pairing were outside this release check.
