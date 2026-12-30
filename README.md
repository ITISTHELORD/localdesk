# LocalDesk 2.4.1

A Windows workspace for chatting with local models, reviewing files and making changes in a working copy. Start with a question or open a project, inspect the proposed changes, then decide what to apply.

[Build](#build-on-windows) · [Optional components](docs/components.md) · [Validation](docs/verification.md) · [Changes](RELEASE-NOTES.md) · [MIT licence](LICENSE)

![LocalDesk showing a follow-up question about two views of a sample weather project](docs/images/workspace.png)

*The interface test uses a fictional weather app and scripted replies. The displayed model is an example.*

## Choose a workflow

| Task | Where to start |
| --- | --- |
| Ask a question | Start a new chat. Choose an installed model and leave the project unset. |
| Read an existing project | Choose **Open a project**. Ask for the file and line that explain a behaviour. Review any excerpts before sharing them with a model. |
| Try an edit | Use a working copy. Review the diff, run the relevant checks and make a backup before applying selected changes to the original. |
| Investigate a stalled run | Open **Activity** for progress and recovery. Confirm the files on disk still match your starting point before resuming. |
| Use a phone | See the [companion setup](docs/components.md#phone-companion). The desktop build works without phone pairing. |

## Build on Windows

Use a short checkout path such as `C:\src\localdesk`. Install the .NET 9 SDK, PowerShell 7 and the ASP.NET Core 9 and .NET 9 runtimes. For the Rust text helper, use 64-bit stable Rust for MSVC, Visual Studio C++ Build Tools and a Windows SDK. The first restore needs the packages pinned in [packages.lock.json](packages.lock.json).

~~~powershell
pwsh -NoProfile -File .\Build.ps1
.\artifacts\native\LocalDesk.exe
~~~

For a .NET build without the optional text library, use a separate output directory through the managed switch.

~~~powershell
pwsh -NoProfile -File .\Build.ps1 -ManagedOnly
.\artifacts\managed\LocalDesk.exe
~~~

The desktop UI is built with Avalonia and C#. The Rust library accelerates supported word and match operations. The managed code handles fallback cases. The build downloads no model weights. [Build details and tests](docs/verification.md) describe the small generated projects and the extra tools some checks require.

## First launch

1. Use a writable installation folder. Store a backup of any existing `data` directory before trying a new version.
2. Start a local model provider such as [Ollama](https://ollama.com/) and install a text model suited to your hardware. Check the endpoint and selected model in LocalDesk.
3. Try a short chat. Add only the files needed for your next question. A configured remote endpoint receives the prompts and content sent to it.
4. For project automation, choose the appropriate optional runtime. Start with a disposable copy of a small project.

LocalDesk stores chat history and preferences under `data` beside the running app. Separate output folders keep separate state. The source archives do not include personal data, an installer, the Cline CLI, the Pi package, browser runtimes, model weights or an iOS binary.

## Contributing

Use a branch and include a minimal generated example and the checks you ran. Never attach a real chat database, model key, browser session, mobile pairing link or a private project to an issue. See [third-party notices](ThirdPartyNotices.txt), [mobile notices](Mobile-notices.txt) and the [dependency inventory](docs/dependencies.md).
