# GUI 双击无反应排查说明（v0.7.1 诊断版）

适用现象：Win11 双击 v0.7.0 Release 里的 `N_m3u8DL-RE-Gui.exe`（win-x64 Native AOT）后
**完全没有窗口、没有提示、没有浏览器页面**。

v0.7.0 是 `WinExe`（无控制台）+ Native AOT，一旦托管代码之前或启动早期抛异常，
进程会直接消失，用户侧看到的正是「双击没反应」。因此 v0.7.1 先解决「可观察性」，
再让用户回传日志来定位。

---

## 一、本版做了什么

### 1. 启动最早阶段落盘日志（Program.Main 第一行）

日志路径按顺序尝试，取第一个可写的：

| 顺序 | 路径 |
| --- | --- |
| 1 | `--log <路径>` 指定的文件 |
| 2 | exe 同目录的 `gui-startup.log` |
| 3 | `%LOCALAPPDATA%\N_m3u8DL-RE\logs\gui-startup.log` |
| 4 | `%TEMP%\N_m3u8DL-RE\gui-startup.log` |

每行同时写到 stdout/stderr，所以 `--console` 时也能直接看到。

记录内容（分阶段，便于定位卡在哪一步）：

```
==== 2026-12-17 18:04:23 ====
[18:04:23.727] [INFO] 日志文件: C:\...\N_m3u8DL-RE\logs\gui-startup.log
[18:04:23.732] [INFO] ==== 启动 ====
[18:04:23.732] [INFO] 进程: C:\...\N_m3u8DL-RE-Gui.exe
[18:04:23.732] [INFO] 工作目录: C:\...\N_m3u8DL-RE-Gui
[18:04:23.733] [INFO] 参数: --port 18123 --no-browser
[18:04:23.734] [INFO] 系统: Microsoft Windows 11 ...
[18:04:23.734] [INFO] 运行时: .NET 10.0.x; AOT=True|False
[18:04:23.735] [INFO] 程序文件: 8301365 字节, 修改时间 ...Z
[18:04:23.736] [INFO] 配置: port=18123, openBrowser=False, console=False
[18:04:23.737] [INFO] 内嵌资源: ...WebAssets.app.js, ...WebAssets.index.html, ...
[18:04:23.740] [INFO] 单实例互斥对象已获取。
[18:04:23.862] [INFO] 监听地址: http://127.0.0.1:18123
[18:04:23.863] [INFO] 已请求打开浏览器: http://127.0.0.1:18123
```

### 2. 顶层异常不再静默

- `Main` 整体 `try/catch`，异常写 `[FATAL]` 完整堆栈落盘，并弹系统 MessageBox
  （`user32!MessageBoxW`）显示异常类型与日志路径。
- 单实例检测到已运行：写日志 + 弹窗提示，而不是默默退出。
- 浏览器启动失败：写 `[WARN]`，Windows 上再用 `cmd /c start` 兜底并记录结果。

### 3. 排查参数

| 参数 | 作用 |
| --- | --- |
| `--console`（等同 `--debug`） | 附加/新建控制台窗口，实时看启动输出（双击启动时用 `AllocConsole`） |
| `--log <路径>` | 指定日志文件，便于写到桌面等好找的位置 |
| `--port <端口>` | 固定端口，便于手动访问；被占用时自动回退随机端口并记录 |
| `--no-browser` | 不自动打开浏览器 |

### 4. 已顺带修掉的三个「静默退出」风险点

| 风险 | v0.7.0 | v0.7.1 |
| --- | --- | --- |
| 单实例互斥 | `Global\N_m3u8DL-RE.Gui`，普通用户缺 `SeCreateGlobalPrivilege` 时抛 `UnauthorizedAccessException` 且无人捕获 | 改用 `Local\`，整体 `try/catch`，异常只告警、不阻止启动 |
| 端口占用 | `UseUrls` 绑定失败直接抛异常退出 | 捕获后回退到随机端口并写日志 |
| 路由 handler | `MapGet(..., (Delegate)...)`，Native AOT 下走 `RequestDelegateFactory` 的反射/表达式构建，裁剪后可能在启动即失败 | 改为直接传 `RequestDelegate`，完全避开 RDF |
| 全球化 | `InvariantGlobalization=false`，AOT 启动依赖 ICU 初始化 | 改为 `true`，减少 AOT 启动期风险 |

### 5. 发布包完整性

- CI 打包从「只 zip 单个 exe」改为 **zip 整个发布目录**（去掉 pdb），
  顺带暴露「发布目录里到底有哪些文件」。
- 启动日志会打印 `内嵌资源:` 一行，若缺少 `WebAssets.*` 资源可一眼看出。

---

## 二、如何用这个包定位问题

本目录的 `N_m3u8DL-RE-Gui_0.7.1_win-x64_selfcontained_diag.zip` 是
**self-contained、非 AOT、非裁剪** 的对照包：解压后无需安装 .NET 运行时。
它与 v0.7.0 的 AOT 包只差「是否 AOT」，可用来区分「AOT 启动问题」与「环境拦截」。
包里的 exe 同样是无控制台的 `WinExe`（与 AOT 包一致），所以双击仍然不会弹窗口，
需要看输出时请加 `--console`，或直接看日志文件。

### 步骤

1. 把 zip **完整解压**到本地目录（不要在压缩包预览里直接双击 exe）。
2. 打开命令行（Win+R → `cmd`），进到解压目录，执行：

   ```
   N_m3u8DL-RE-Gui.exe --console --port 18123 --no-browser --log "%USERPROFILE%\Desktop\gui-startup.log"
   ```

3. 观察控制台窗口是否有输出；随后在浏览器访问 <http://127.0.0.1:18123>。
4. 把 `桌面\gui-startup.log` 整个文件回传。

### 判定表

| 观察结果 | 结论 | 下一步 |
| --- | --- | --- |
| 连 `gui-startup.log` 都没有生成，控制台无任何输出，任务管理器里进程一闪就没 | 进程还没进入托管 `Main`：被安全软件/组策略拦截、SmartScreen 静默阻止，或 exe 文件不完整 | 见「三、无日志时」 |
| 日志有「==== 启动 ====」但没有「监听地址」 | 进程起来了，卡在启动链路（互斥、内嵌资源、Kestrel 绑定） | 看最后一行 `[WARN]/[FATAL]`，按提示处理 |
| 日志有「监听地址」但没有「已请求打开浏览器」 | 服务已起来，浏览器启动环节出错（默认浏览器关联异常、被策略禁用） | 手动访问该地址即可正常使用，属于非致命问题 |
| 日志有「监听地址」和「已请求打开浏览器」，但浏览器没出现 | 浏览器进程被系统/安全软件拦下，或页面在其它窗口 | 手动访问地址确认服务可用 |
| 有 `[FATAL]` 且弹窗出现 | 启动异常已捕获 | 把堆栈回传 |
| 有「检测到已有实例，本次启动退出。」 | 上一次进程还活着（可能没界面） | 任务管理器结束 `N_m3u8DL-RE-Gui.exe` 后重试 |

`--port 18123` 的意义：端口固定后可以直接用浏览器验证「服务是否真的起来了」，
从而把「进程没起来」和「起来了但没开浏览器」彻底分开。

---

## 三、无日志时的排查

日志完全没生成，说明还没执行到我们的第一行托管代码，按下列顺序排除：

1. **文件被标记为「来自 Internet」**
   右键 exe → 属性 → 底部若有「解除锁定（Unblock）」勾选并确定，再试。
   （从 GitHub 下载的 zip 解压出的文件会带 Mark-of-the-Web）
2. **安全软件拦截**
   查看 Windows 安全中心 → 病毒和威胁防护 → 保护历史记录；第三方杀软同理。
   Native AOT 单文件 exe 被杀软误报是常见情况，可先加白名单再试。
3. **SmartScreen**
   若出现「Windows 已保护你的电脑」，点「更多信息 → 仍要运行」。
4. **文件不完整 / 解压失败**
   对比 zip 大小与 Release 页一致，必要时重新下载；
   本版日志会打印 exe 字节数，可用于核对。
5. **对照包验证**
   用本目录的非 AOT 包做同样操作：
   - 非 AOT 包有日志、AOT 包无日志 → 问题在 AOT 产物本身（ILC/运行时），需要重新出 AOT 诊断包。
   - 两个包都无日志 → 问题在本机环境（拦截、策略、权限）。

---

## 四、v0.7.0 高概率根因（按可能性排序）

1. **WinExe + 无顶层异常处理**：启动期任何异常都变成「双击没反应」，这是现象能成立的前提。
2. **`Global\` 命名互斥对象**：普通用户/受限账户可能 `UnauthorizedAccessException`，
   正好发生在启动早期，表现与现象完全一致。
3. **端口/绑定失败**：若默认端口被占（例如上次实例残留），`UseUrls` 抛 `IOException` 后进程退出。
4. **Native AOT + `MapGet(Delegate)`**：handler 走 `RequestDelegateFactory`，
   裁剪后可能抛 `InvalidOperationException`/`NotSupportedException`，同样发生在启动早期。
5. **安全软件/ MOTW 拦截**：进程根本没起来，日志为空。

第 2、3、4 条在 v0.7.1 已修；第 1 条已加日志与弹窗；第 5 条需要本机确认。

---

## 五、后续建议（未在本版实施）

- 给 GUI exe 加代码签名，显著降低 SmartScreen / 杀软误报。
- 增加 `--selftest`：只做「写日志 + 绑端口 + 退出」，用于快速判断环境。
- 在 CI 中同时产出 AOT 与非 AOT 两个包，Release 页并列提供。
- 收集到日志后，如确认是 AOT 专属问题，可在 AOT 包中加入崩溃转储
  （`DOTNET_DbgEnableMiniDump=1`）以拿到原生崩溃栈。

## 六、如何产出 AOT 诊断包

本沙箱为 Linux 且无 clang，无法本地做 Native AOT 交叉编译；AOT 包需在 Windows 或 CI 上产出：

```
dotnet publish src/N_m3u8DL-RE.Gui -r win-x64 -c Release -o artifact-gui
```

或在仓库推送 `gui-v0.7.1` tag，由 `.github/workflows/build_gui.yml`（`windows-latest`）
构建并发布 Release（本次按要求未推送）。
