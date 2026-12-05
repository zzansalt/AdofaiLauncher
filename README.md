<p align="left">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/adofailauncher-horizontal-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="assets/brand/adofailauncher-horizontal-color.svg">
    <img alt="AdofaiLauncher" src="assets/brand/adofailauncher-horizontal-color.svg" height="64">
  </picture>
</p>

A lightweight Windows desktop launcher for **A Dance of Fire and Ice (ADOFAI)** that brings Unity Mod Manager (UMM), mods, TUF custom charts, mod instances, and backups together in one place.

> **한국어 안내는 아래 [한국어 가이드](#한국어-가이드)를 참고하세요.**

---

## Download & Installation

1. Go to the **[Latest Release](https://github.com/zzansalt/AdofaiLauncher/releases/latest)** page.
2. Download and run **`AdofaiLauncher-win-Setup.exe`** (recommended — supports automatic updates).
   - A portable ZIP (`AdofaiLauncher-win-Portable.zip`) is also available if you prefer not to install.
3. Launch **AdofaiLauncher** from the Start Menu or desktop shortcut.

**Requirements:** Windows 10 / 11 (64-bit) and a Steam installation of *A Dance of Fire and Ice*.

---

## Features

- **Automatic Game Detection & Quick Launch** — Automatically finds your Steam ADOFAI installation (including secondary Steam libraries) or lets you pick the folder manually.
- **Unity Mod Manager (UMM)** — Install, update, or cleanly uninstall UMM with one click without touching original game files.
- **Mod Management** — Install mods from the built-in catalog or any external UMM `.zip`, toggle mods on/off, update, and safely remove launcher-tracked mods.
- **TUF Custom Charts & Direct Map Launch** — Search *The Universal Forums (TUF)* with PGU difficulty range filtering (`P1–U20`), sorting, and pagination; import external `.zip` charts; bookmark favorites; and open charts directly inside ADOFAI using the bundled **Map Bridge** mod (with a chart picker when a folder contains multiple `.adofai` files such as `main.adofai` and `backup.adofai`).
- **Mod Instances (Profiles)** — Create, clone, and switch between mod setups with isolated per-mod settings and zero game file duplication.
- **Backup & Restore** — Export your settings, instances, mods, and maps into a single verified `.zip` backup and restore safely at any time.
- **Themes, Languages & Auto-Updates** — Switch seamlessly between Light/Dark themes and English/Korean, with automatic update notifications via GitHub Releases.

---

## Quick Start

1. **Set Game Path** — Open the **Home** or **Settings** tab and click **Auto-Detect** (or **Browse**) to locate `A Dance of Fire and Ice`.
2. **Install UMM** — Go to the **Mods** tab and click **Install UMM**.
3. **Add Mods or Maps** — Install mods from the catalog / external ZIP, or search & download charts in the **Maps** tab.
4. **Launch a Map Directly** — Install the built-in **Map Bridge** mod (prompted automatically on first map launch), then click **Play** on any installed map.

---

## Data & Safety

- All launcher data (settings, instances, mod/map store, and logs) is stored in `%LOCALAPPDATA%\AdofaiLauncher`.
- Original ADOFAI game files are never modified when uninstalling UMM or tracked mods.
- Mod/instance changes and backup restores are automatically blocked while ADOFAI is running to prevent file corruption.

---

<a id="한국어-가이드"></a>
## 한국어 가이드

**AdofaiLauncher**는 **얼음과 불의 춤(A Dance of Fire and Ice)**을 위한 Windows 런처입니다. UMM 설치, 모드/인스턴스 관리, TUF 맵 검색 및 바로 실행, 전체 백업/복원을 한 곳에서 간편하게 사용할 수 있습니다.

### 다운로드 및 설치

1. **[최신 릴리즈 페이지](https://github.com/zzansalt/AdofaiLauncher/releases/latest)**로 이동합니다.
2. **`AdofaiLauncher-win-Setup.exe`**를 내려받아 실행합니다. (설치 버전은 GitHub Releases 자동 업데이트를 지원합니다.)
   - 무설치 버전을 원하면 `AdofaiLauncher-win-Portable.zip`을 압축 해제해 실행할 수 있습니다.

### 주요 기능

- **게임 경로 자동 탐색 & 빠른 실행**: Steam 라이브러리에서 얼불춤 설치 폴더를 자동으로 찾아 연결합니다.
- **UMM 원클릭 관리**: 공식 Unity Mod Manager 설치, 업데이트, 원본 파일을 보존하는 깔끔한 제거를 지원합니다.
- **모드 관리**: 기본 카탈로그 또는 외부 모드 `.zip` 설치, 활성화/비활성화 토글, 런처 추적 모드 안전 삭제를 제공합니다.
- **TUF 맵 검색 & 바로 실행**: PGU 난이도 범위(`P1~U20`), 정렬, 페이지 탐색으로 TUF 맵을 검색·설치하고, 외부 맵 `.zip` 가져오기 및 즐겨찾기를 지원합니다. 내장 **맵 연동 모드(Map Bridge)**를 설치하면 런처에서 바로 얼불춤으로 맵을 열 수 있으며, `main.adofai` / `backup.adofai` 등 여러 채보가 있는 경우 원하는 파일을 선택해 실행할 수 있습니다.
- **모드 인스턴스**: 게임 파일을 복제하지 않고 목적별 모드 구성과 모드별 설정을 분리해 전환할 수 있습니다.
- **백업 및 복원**: 설정, 인스턴스, 모드, 맵을 무결성 검증이 포함된 단일 `.zip` 파일로 백업·복원합니다.
- **언어 / 테마 / 자동 업데이트**: 설정에서 **English / 한국어** 및 **라이트 / 다크 테마**를 즉시 전환할 수 있으며, 새 버전이 배포되면 자동으로 안내합니다.

### 데이터 저장 위치 및 안전 안내

- 런처 데이터와 로그는 `%LOCALAPPDATA%\AdofaiLauncher`에 저장됩니다.
- 얼불춤이 실행 중일 때는 데이터 손상을 막기 위해 모드/인스턴스 변경 및 백업 복원이 자동으로 차단됩니다.
