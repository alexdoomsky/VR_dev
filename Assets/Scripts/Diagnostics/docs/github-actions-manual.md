# GitHub Actions manual — automatic builds for Lab #8 (point 3)

Goal: two build configurations on every push to `main` / pull request:

1. **Windows client** (Standalone Windows x64)
2. **Android VR client** (APK/AAB for the VR headset)

This manual tells you exactly what to create, what YAML to put there, which
Settings to verify, which Secrets are needed, how to provide a Unity license for
CI, how to run the workflow and where to find the artifacts.

Nothing here has been executed or published yet — the workflow files below are
prepared but **not** committed/activated by this task.

---

## 0. What must exist in the repository

```
VR_dev/
├── .github/
│   └── workflows/
│       └── build.yml        <- the only new file you create on GitHub
├── ProjectSettings/          <- already in repo
├── Packages/                <- already in repo
└── Assets/                  <- already in repo
```

The workflow uses a **Unity accelerator runner image** or a self-hosted runner with
the Unity Editor installed. Two options are described below; option A (GitHub-hosted
with the game-ci/docker image) is recommended.

---

## 1. Verify project settings before the first CI build

Open the project in Unity 6000.3.10f1 and check:

1. **Active Input Handling**: `Both` or `Input System Package (New)` only
   (Project Settings → Player → Other Settings). The project uses the New Input
   System asset `InputSystem_Actions.inputactions`.
2. **Scenes in build**: File → Build Settings must contain at least
   `MainMenu`, `Tank_PC`, `Tank_VR` (they are already listed in
   `ProjectSettings/EditorBuildSettings.asset`).
3. **Android setup** (for the VR build):
   * Install Android Build Support module in Unity Hub (SDK + NDK + OpenJDK).
   * Project Settings → Player → Android: set **Minimum API level** ≥ 29 for
     OpenXR/VR headsets; set **Scripting Backend = IL2CPP**, **Target Architectures = ARM64**.
   * XR Plug-in Management: make sure an OpenXR provider for Android is enabled
     (the project already has `com.unity.xr.androidxr-openxr`, `com.unity.xr.openxr`,
     `com.unity.xr.arfoundation` in Packages/manifest.json).
   * If the VR headset needs Oculus/Meta or OpenXR features in the manifest, check
     `Assets/XR/AndroidXR` settings and add any required Android manifest
     modifications via Project Settings → Player → Publishing Settings (custom
     `MainManifest` / `AndroidManifest`).
4. **Steam dependency**: the project references Steamworks.NET via a git URL in
   `Packages/manifest.json`. CI must have git access to GitHub (it does by default
   for public repos; for a private repo add a `token` — see Secrets below).
5. **Signing**: for a release Android build you need a keystore. For a first CI
   smoke build you can leave unsigned (see workflow: it builds an unsigned APK
   unless keystore secrets are provided).

---

## 2. Secrets to create on GitHub

Repository → Settings → Secrets and variables → Actions. Add:

| Secret | Required for | What it is |
|---|---|---|
| `UNITY_LICENSE` | any Unity activation-based CI build | Base64-encoded Unity license file (see §4) OR an activation token from the Unity UI dashboard, depending on the chosen method. |
| `UNITY_SERIAL` | Personal license via Unity Hub activation | Unity Pro/Plus serial (only if you use serial activation). |
| `ANDROID_KEYSTORE_BASE64` | signed Android build | Base64 of the `.keystore` file. |
| `ANDROID_KEYSTORE_PASSWORD` | signed Android build | Keystore password. |
| `ANDROID_KEY_ALIAS` | signed Android build | Key alias. |
| `ANDROID_KEY_PASSWORD` | signed Android build | Key password. |

Variables (Settings → Secrets and variables → Actions → Variables tab), optional:

| Variable | Meaning |
|---|---|
| `UNITY_VERSION` | e.g. `6000.3.10f1` — must match `ProjectSettings/ProjectVersion.txt`. |

---

## 3. The workflow file

Create `.github/workflows/build.yml` with the following content.
It builds **Windows client** and **Android VR client** on push to `main` and on
pull requests, and uploads both as artifacts with 30-day retention.

```yaml
name: Build Clients

on:
  push:
    branches: [ main ]
  pull_request:
    branches: [ main ]
  workflow_dispatch:        # allows manual run from the Actions tab

env:
  UNITY_VERSION: 6000.3.10f1
  PROJECT_NAME: VR_dev

jobs:
  build:
    name: Build ${{ matrix.target }}
    runs-on: ubuntu-latest
    strategy:
      fail-fast: false
      matrix:
        include:
          - target: StandaloneWindows64
            buildTarget: Win
            artifact: WindowsClient
          - target: Android
            buildTarget: Android
            artifact: AndroidVRClient

    steps:
      - name: Checkout
        uses: actions/checkout@v4
        with:
          lfs: false

      # Cache the Library folder to speed up subsequent builds
      - name: Cache Library
        uses: actions/cache@v4
        with:
          path: Library
          key: Library-${{ matrix.target }}-${{ hashFiles('Packages/manifest.json', 'ProjectSettings/ProjectVersion.txt') }}
          restore-keys: |
            Library-${{ matrix.target }}-
            Library-

      - name: Unity builder
        uses: game-ci/unity-builder@v4
        env:
          UNITY_LICENSE: ${{ secrets.UNITY_LICENSE }}
          UNITY_EMAIL: ${{ secrets.UNITY_EMAIL }}
          UNITY_PASSWORD: ${{ secrets.UNITY_PASSWORD }}
        with:
          projectPath: .
          unityVersion: ${{ env.UNITY_VERSION }}
          targetPlatform: ${{ matrix.target }}
          buildsPath: Builds
          versioning: None

      # Optional: sign the Android build if keystore secrets exist
      - name: Sign Android build
        if: matrix.target == 'Android' && secrets.ANDROID_KEYSTORE_BASE64 != ''
        env:
          KEYSTORE_BASE64: ${{ secrets.ANDROID_KEYSTORE_BASE64 }}
          KEYSTORE_PASSWORD: ${{ secrets.ANDROID_KEYSTORE_PASSWORD }}
          KEY_ALIAS: ${{ secrets.ANDROID_KEY_ALIAS }}
          KEY_PASSWORD: ${{ secrets.ANDROID_KEY_PASSWORD }}
        run: |
          sudo apt-get update && sudo apt-get install -y zipalign apksigner
          echo "$KEYSTORE_BASE64" | base64 -d > release.keystore
          APK=$(find Builds/Android -name "*.apk" | head -1)
          zipalign -f 4 "$APK" aligned.apk
          apksigner sign --ks release.keystore \
            --ks-pass pass:"$KEYSTORE_PASSWORD" \
            --key-alias "$KEY_ALIAS" \
            --ks-key-alias "$KEY_ALIAS" \
            --key-pass pass:"$KEY_PASSWORD" \
            --out "$APK" aligned.apk

      - name: Upload artifact
        uses: actions/upload-artifact@v4
        with:
          name: ${{ matrix.artifact }}
          path: Builds/${{ matrix.target }}
          retention-days: 30
```

Notes:

* `game-ci/unity-builder@v4` runs Unity in batch mode inside a Docker image that
  already contains the requested Unity version. It handles activation via
  `UNITY_LICENSE` (see §4).
* If you prefer a **self-hosted runner** with Unity installed manually, replace the
  `game-ci/unity-builder` step with:

```yaml
      - name: Build ${{ matrix.target }}
        run: |
          /opt/unity/Editor/Unity -batchmode -nographics -quit \
            -projectPath "$GITHUB_WORKSPACE" \
            -buildTarget ${{ matrix.target }} \
            -executeMethod BuildScript.PerformBuild \
            -logFile -
```

  and add an `Assets/Editor/BuildScript.cs` with a `PerformBuild()` method that
  calls `BuildPipeline.BuildPlayer`. This option requires more setup; prefer the
  game-ci action for the lab.

---

## 4. Unity license for CI

Two supported methods:

### A. Unity Personal/Plus license file (recommended for this lab)

1. Open Unity Hub → sign in → License activation → **Manual activation**.
2. Unity Hub writes a license file, typically at:
   * Linux: `~/.local/share/unity3d/Unity/Unity_lic.ulf`
   * Windows: `%PROGRAMDATA%\Unity\LICENSE\Unity_lic.ulf`
3. Base64-encode it: `base64 -w0 Unity_lic.ulf`
4. Add the result as repository secret `UNITY_LICENSE`.
5. The game-ci action activates Unity with this license inside the container.

Important: a **free Personal license** is allowed for CI builds of your own
projects, but Unity's EULA terms for organization/seat limits apply. If the
organization requires it, use a **Pro/Plus seat** or a **Unity activation token**
from the Unity UI dashboard (https://licenseunity.unity3d.com) and pass it as
`UNITY_ACTIVATION_TOKEN` instead.

### B. Activation token (Unity Pro seats)

Create a token in the Unity UI dashboard, store it as secret
`UNITY_ACTIVATION_TOKEN`, and pass it in the `env:` block of the builder step.

---

## 5. How to run the workflow

1. Commit `.github/workflows/build.yml` to `main` (or open a PR — the workflow
   also runs on pull requests).
2. GitHub → repository → **Actions** tab. The "Build Clients" workflow appears
   automatically after the first push that touches the workflow file or `main`.
3. To run manually: Actions → Build Clients → **Run workflow**.
4. Watch the two matrix jobs (`StandaloneWindows64`, `Android`) in the run log.

---

## 6. Where to find the results

* Run page → **Artifacts** section at the bottom of the summary:
  * `WindowsClient` — the standalone Windows build folder (zip download).
  * `AndroidVRClient` — the Android build (APK/AAB).
* Artifacts are kept for **30 days** (`retention-days: 30`).
* For an Android headset: download the APK artifact, install with
  `adb install -r build.apk` (or side-load via the headset browser).

---

## 7. Additional project settings CI may need

* **Android package name / keystore**: set in Project Settings → Player →
  Publishing Settings; provide the keystore via secrets (§2) for signed builds.
* **Steam**: the Steamworks.NET package is fetched from git; no extra secret is
  needed for a public repo. For a **private** repo, `actions/checkout` uses the
  built-in `GITHUB_TOKEN` which is enough for packages hosted in the same repo;
  for packages in other private repos add a `token` input to checkout or an
  `https://<token>@github.com/...` rewrite in `Packages/manifest.json` (not
  recommended — prefer a PAT secret if ever needed).
* **Build target scenes**: ensure `MainMenu`, `Tank_PC`, `Tank_VR` are in
  Build Settings (they are). The workflow builds whatever is in
  `ProjectSettings/EditorBuildSettings.asset`.
* If the Android VR build fails on missing XR provider settings, verify
  `ProjectSettings/XRSettings.asset` and the AndroidXR loader configuration in
  the editor first, then re-run CI.