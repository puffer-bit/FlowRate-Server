> [!WARNING]
> FlowRate Server is still under development. Bugs, incomplete features, and breaking changes may occur.

> [!CAUTION]
> **End-to-end encryption is not implemented yet.** Messages, files and other chat content are not encrypted end-to-end. The server operator can read **any** message, including private chats and groups. Do not treat FlowRate as private from the server's administrator.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/AppIcons/RoundedCube/svg/wordmark-on-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="assets/AppIcons/RoundedCube/svg/wordmark-on-light.svg">
    <img src="assets/AppIcons/RoundedCube/svg/wordmark-on-light.svg" alt="FlowRate Server" width="720">
  </picture>
</p>

# FlowRate Server

The server side of FlowRate: text chats, voice and video sessions, push notifications and a browser control panel.
Deploy it on your own Linux server (x64 or arm64), then share the server address with your community.
It runs as two containers: `server` (chat server and control panel) and `mediasoup` (the SFU that forwards voice,
video and screen sharing). No separate database is needed.

## Client compatibility

FlowRate Server 1.0.0 speaks protocol 4 and accepts FlowRate Client 1.0.0 or newer; older clients are refused
when they connect. Protocol 4 grows only by optional additions, so later 1.x servers and clients keep working
together.

## Quick start

Run this on the machine that will host FlowRate. It installs the newest release, pre-releases included, using images from ghcr.io:

```sh
curl -fsSL "$(curl -fsSL https://api.github.com/repos/puffer-bit/FlowRate-Server/releases \
    | grep -o 'https://[^"]*/releases/download/[^"]*/install.sh' | head -n 1)" | sudo sh
```

Then open the [control panel](https://github.com/puffer-bit/FlowRate-Server/wiki/Control-Panel), create its first administrator and connect a client to
`<server-ip>:26666`. Installer options, building from source and a first connection check are in
[Installation](https://github.com/puffer-bit/FlowRate-Server/wiki/Installation).

## Documentation

The guide for the person who runs the server is in the [wiki](https://github.com/puffer-bit/FlowRate-Server/wiki) ([на русском](https://github.com/puffer-bit/FlowRate-Server/wiki/Главная)).

| Section | Pages |
|---|---|
| Setup | [Installation](https://github.com/puffer-bit/FlowRate-Server/wiki/Installation) · [Configuration (`.env`)](https://github.com/puffer-bit/FlowRate-Server/wiki/Configuration) · [Network and ports](https://github.com/puffer-bit/FlowRate-Server/wiki/Network-and-Ports) · [Control panel](https://github.com/puffer-bit/FlowRate-Server/wiki/Control-Panel) · [Certificates and domains](https://github.com/puffer-bit/FlowRate-Server/wiki/Certificates-and-Domains) |
| People and access | [Roles and permissions](https://github.com/puffer-bit/FlowRate-Server/wiki/Roles-and-Permissions) · [Login and security](https://github.com/puffer-bit/FlowRate-Server/wiki/Login-and-Security) · [Moderation](https://github.com/puffer-bit/FlowRate-Server/wiki/Moderation) |
| Optional features | [Push notifications](https://github.com/puffer-bit/FlowRate-Server/wiki/Push-Notifications) · [SFU nodes](https://github.com/puffer-bit/FlowRate-Server/wiki/SFU-Nodes) · [PostgreSQL](https://github.com/puffer-bit/FlowRate-Server/wiki/PostgreSQL) · [Web client](https://github.com/puffer-bit/FlowRate-Server/wiki/Web-Client) |
| Maintenance | [Updates and backups](https://github.com/puffer-bit/FlowRate-Server/wiki/Updates-and-Backups) · [Troubleshooting](https://github.com/puffer-bit/FlowRate-Server/wiki/Troubleshooting) · [Compatibility](https://github.com/puffer-bit/FlowRate-Server/wiki/Compatibility) |

For source builds, tests and the repository layout, see the [development guide](DEVELOPMENT.md); notes on how
parts of the server work are in [`docs`](docs).

## License

FlowRate Server is licensed under the [GNU Affero General Public License v3.0](LICENSE) (`AGPL-3.0-only`),
starting with version 0.5.1. Releases up to 0.4.1 were published under the MIT License and stay under it.

Run a modified server for other people and the AGPL asks you to offer them its source code. The protocol
definitions in `src/Shared` are a separate repository under the MIT License.

Contributions need a signed [contributor license agreement](CLA.md): the first pull request asks for it.
