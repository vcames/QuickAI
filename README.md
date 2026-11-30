# QuickAI
![QuickAI Logo](icon.ico)

A local, multi-model AI desktop assistant with RAG, Agent capabilities, and VRM digital human support.

## ⚠️ Asset Notice (Pure Tool Mode)
To ensure maximum open-source compliance, this repository **does not include any 3D model assets** (e.g., `.vrm` files). 
QuickAI acts as a pure rendering and interaction tool. 

To use the digital human feature:
1. Obtain a VRM 0.0/1.0 model that permits your intended use (e.g., from [VRoid Hub](https://hub.vroid.com/)).
2. Rename the file to `model.vrm`.
3. Place it in the same directory as `QuickAI.exe`.

## Prerequisites
- Windows 10/11
- Microsoft Edge WebView2 Runtime (usually pre-installed)

## Building from Source

QuickAI is designed to be cross-compiled for Windows from a Linux/macOS environment (or via WSL/Git Bash on Windows). 

### Prerequisites

Before building, ensure you have the following installed on your system:
- **.NET 8 SDK** ([Download](https://dotnet.microsoft.com/download/dotnet/8.0))
- **Python 3.x** (Required for packaging the installer payload)
- **Git**
- **Bash** (Linux, macOS, or Git Bash/WSL on Windows)

### 1. Clone the Repository

```bash
git clone https://github.com/vcames/QuickAI.git
cd QuickAI
```

### 2. Configure Settings

The repository provides a template for your configuration. Copy it and fill in your specific API keys, model endpoints, and preferences:

```bash
cp appsettings.example.json appsettings.json
```
*⚠️ **Note:** `appsettings.json` is included in `.gitignore` to prevent accidental leakage of your API keys. Never commit your real credentials to the repository.*

### 3. Prepare Assets (Optional but Recommended)

As a pure tool, QuickAI does not bundle 3D models. To test the digital human feature locally before building:
1. Download a VRM 0.0/1.0 model (e.g., from [VRoid Hub](https://hub.vroid.com/)).
2. Rename the file to `model.vrm`.
3. Place it in the root directory of the project.

### 4. Build the Project

Make the build scripts executable, then run the all-in-one build script:

```bash
# Grant execution permissions to all scripts
chmod +x scripts/*.sh

# Run the full build pipeline
./scripts/build_all.sh
```

#### Build Script Options
The `build_all.sh` script automatically reads the `<Version>` from `QuickAI.csproj`. You can control the build process with the following flags:
- `./scripts/build_all.sh --clean` : Wipes `bin/`, `obj/`, and `dist/` directories before building.
- `./scripts/build_all.sh --no-setup` : Skips building the Windows installer (useful for quick iteration).
- `./scripts/build_all.sh --no-update` : Skips generating the update package.

### 5. Build Artifacts

Upon successful completion, the `dist/` directory will contain the following artifacts:

| Path | Description |
| :--- | :--- |
| `dist/release/` | The portable program folder containing `QuickAI.exe`, `QuickAI.Updater.exe`, and all dependencies. |
| `dist/QuickAI-Setup-<version>.exe` | A single-file, self-contained Windows installer (approx. 200MB). |
| `dist/update/` | The update package directory, containing `version.json` and the `files/` folder for the auto-updater. |

### 6. Continuous Integration (CI)

This project includes a GitHub Actions workflow (`.github/workflows/build-and-sign.yml`). When you push to the `main` branch or create a tag (e.g., `v3.38.2`), it will automatically:
1. Build the release, setup, and update packages on an Ubuntu runner.
2. Submit the installer executable to **SignPath** for open-source code signing.
3. Publish the signed artifacts to the GitHub Actions artifacts list (or GitHub Releases, if configured).

### 7. Screenshots
![Screenshot](Screenshots/s1.png)
![Screenshot](Screenshots/s2.png)
![Screenshot](Screenshots/s3.png)
![Screenshot](Screenshots/s4.png)
![Screenshot](Screenshots/s5.png)
![Screenshot](Screenshots/s6.png)
