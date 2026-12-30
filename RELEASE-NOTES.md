# LocalDesk 2.4.1

This source update brings the desktop workspace, project tools and phone client into one buildable checkout.

- Start with a simple chat, attach files or work against a project copy. Review proposed edits, restore interrupted work and check for changes to the original before applying a result.
- Use adaptive effort and context options with compatible local models. The Pi integration, Cline workflow and specialised model presets remain optional.
- Build the C# desktop app with the Rust text helper or use the managed fallback. Configure local runtime and model directories without editing the source.
- Restore compiler references through a locked NuGet graph. The release includes the web companion and the source of the optional iOS wrapper.

**Source release.** Build from [the instructions](README.md#build-on-windows). There is no bundled installer, model, signed iOS application or chat data. Back up the data folder before testing a new build.

Both variants passed twelve checks each. See [verification](docs/verification.md) for the prerequisites and limits.
