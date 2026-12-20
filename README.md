# AssetAudit / 资产体检

- [English](#english) — 1. Features · 2. Install · 3. Limits · 4. Next
- [中文](#中文) — 一、功能 · 二、安装 · 三、局限 · 四、下一步

> Cities: Skylines 1.21.2-f5 (offline / non-Steam build). 城市天际线 1.21.2-f5（离线版）. Self-made, personal use. 自制，个人使用。

## English

**AssetAudit 0.1.0** — Read-only report of which DLC/prefab assets are loaded and which are actually used in the city, with texture memory estimates. Helps decide which DLC to disable to save memory.

### 1. Features

- Groups loaded prefabs by required expansion / modder pack.
- Scans placed buildings, networks, props, trees, vehicles.
- Writes CSV; no patches, no save changes.

### 2. Install

Building on section 1, installing is a file copy. Tested on 1.21.2-f5 only.

1. Copy the release folder `AssetAudit` (dll + CitiesHarmony.API.dll if present) to `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\`.
2. Requires the Harmony mod (CitiesHarmony) unless the mod is read-only.
3. Enable it in Content Manager → Mods. All settings are in Options → Mod Settings and apply immediately.

### 3. Limits

- Memory numbers are estimates.

### 4. Next

Report issues with the game's `output_log.txt`; the mod logs with its own prefix.

---

## 中文

**资产体检 0.1.0**：只读统计：加载了哪些 DLC 的资产、城里实际用到哪些，并估算贴图内存，帮你决定裁掉哪些 DLC 省内存。

### 一、功能

- 按所需 DLC / 内容包给已加载资产分组。
- 扫城里摆着的建筑、道路、道具、树、车辆。
- 输出 CSV；不打补丁、不改存档。

### 二、安装

承接上一节，安装就是拷文件。只在 1.21.2-f5 上测过。

1. 把发布包里的 `AssetAudit` 文件夹（dll，以及附带的 CitiesHarmony.API.dll）拷到 `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\`。
2. 需要先装 Harmony（CitiesHarmony），只读类 mod 除外。
3. 在「内容管理器 → 模组」里勾选。设置都在「选项 → 模组设置」，改了立即生效。

### 三、局限

- 内存是估算值。

### 四、下一步

遇到问题附上游戏的 `output_log.txt`，本 mod 的日志都带自己的前缀。
