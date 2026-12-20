# Unity Editor 6000.7.1f1 升级记录（2026-12-19）

## 已验证

- 新编辑器：`C:\Programs\Unity\Unity Foundation\Unity\Hub\Editor\6000.7.1f1\Editor\Unity.exe`，`Unity.exe -version` 输出 `6000.7.1f1`（revision `d6f3d73be958`，2026-12-17 发布的 LTS recommended）。仅基础编辑器 + 内置 `windowsstandalonesupport`（Mono），与旧 6000.3.18f1 的模块集一致；未装 Android / IL2CPP 模块。
- 已登记到 Unity Hub `%APPDATA%\UnityHub\editors-v2.json`（manual 条目）。6000.3.18f1 与 2022.3.57f1c2 保留未卸载。编辑该文件时若 Hub 已在运行，其内存列表仍是旧的，打开工程会报 missing editor version；需完全结束 `Unity Hub.exe` 进程再启动，启动日志 `LocatedEditorStorage | 3 located editors found in storage` 即生效。
- Lab 工程用 6000.7.1f1 batchmode 打开并完成升级：`Packages/manifest.json` 与 `packages-lock.json` 自动升级（URP/core/shadergraph 17.3.0 → 17.7.0，inputsystem 1.19.0 → 6.7.0，test-framework 1.6.0 → 1.9.0，timeline 1.8.12 → 6.7.0，ugui 2.0.0 → 2.7.0，ai.navigation 2.0.13 → 2.0.17 等）；`ProjectSettings/ProjectVersion.txt` → `6000.7.1f1 (d6f3d73be958)`。注意 `Packages/`、`ProjectSettings/` 在本仓库 `.git/info/exclude` 中，不显示为 git 改动。
- API 破坏性变更：`Object.GetInstanceID()` 在 6.7 为 CS0619 报错（"Use GetEntityId instead"），共 5 个文件 7 处，已迁移到 `EntityId`：
  - `Assets/Mine/Shaders/PostProcess/PCSS/PCSSFeature.cs`：`m_Histories` 改 `Dictionary<EntityId, CameraHistory>`，`EnsureHistory` / `PruneStaleHistories` 改用 `EntityId`，取 `cameraData.camera.GetEntityId()`。
  - `Assets/Mine/Shaders/PostProcess/SSGI/SSGITemporalFilter.cs`：`HistoryKey._shaderId` / `_environmentId` 改 `EntityId`（默认 `default`）；`_histories` 改 `Dictionary<EntityId, CameraHistory>`，`_cameraId`、`Ensure` / `EnsureColor` 参数、`ReleaseUnusedHistories` 一并改用 `EntityId`。
  - `AOFeature.cs`、`DiffuseGIFeature.cs`：历史键传入 `_material.shader.GetEntityId()`。
  - `SpecularGIFeature.cs`：传入 shader 与 `environment.GetEntityId()`（空时 `EntityId.None`）。
  - `Validation~` 目录下脚本仍有旧 `GetInstanceID()` 反射/断言，但 Unity 不编译 `~` 目录，本次未改。
- 其余编译警告（非阻塞）：6 处 CS0618 `FindObjectsByType(FindObjectsSortMode)`（`PickerFeature.cs`、`TransparentLightPass.cs`）；2 处 CS0414 `InteractionManager._rendererIndex`。
- Unity 自动改动 50 个已跟踪文件（尚未提交）：Shader Graph 材质 `version 10 → 11` 及新增 `_ScreenSpaceReflectionsContributeTransparent` / `_WritesColor` 等属性；`Assets/Settings/DefaultVolumeProfile.asset` 新增 URP 默认 Volume Override；`UniversalRenderPipelineGlobalSettings.asset` 字段更名与新增资源条目。
- 第二次 batchmode 打开干净退出（exit 0，无编译错误/警告）。batchmode 日志显示使用 D3D12（RTX 5070），但未进入渲染验证。

## 安装陷阱（已验证）

- Unity NSIS 安装器 `/D=<路径>` 在 `LongPathsEnabled=0` 的 Windows 上会静默跳过最终路径超过 259 字符的文件。装到 `...\Hub\Editor\6000.7.1f1\Editor`（路径过长）时 BuiltInPackages 丢失 73 个文件（URP/Core 的 `ScreenSpaceReflectionDepthNormalOnlyTransparentPass.cs`、`MaterialReferenceChanger.cs` 及 `.meta`），导致内置包自身编译失败。
- 修正方法：管理员权限（UAC）静默安装到短路径 `C:\Unity67`，再把 `Editor` 目录移到正式位置，并修正 `HKLM\SOFTWARE\Unity Technologies\Installer\Unity 6000.7.1f1\Location x64` 与卸载键 `UninstallString` / `DisplayIcon`。
- 编辑器安装修好后，`Library/PackageCache` 中过期缺失的内置包副本仍会被复用，必须删除 `Library/PackageCache` 和 `Library/PackageManager` 才会重新从完整内置包解出（重新下载 registry 包 + clone git 包）。
- 下载：`download.unity3d.com` 在本机直连与香港节点都会 302 到 `download.unitychina.cn`（6000.7.1f1 尚未同步，404）；切 Clash 美国 A02 节点后 200，约 4.5–5 MB/s。MD5 `051829ad87db4f208d7f07225248fd72` 与 API `integrity` 的 base64 一致。

## 未验证

- GUI 打开工程后的场景渲染与全部 Shader 变体编译（batchmode 未真正渲染；需人工在 Editor 中确认）。
- UniStorm 工程同样锁定 6000.3.18f1，未升级。
