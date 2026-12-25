<h1 align="center">余量监控 · RemainingMonitor</h1>

<p align="center">在 Windows 屏幕边缘，随时查看外设电量和 Codex 剩余额度。</p>

<p align="center">
  <a href="https://github.com/daofeng377/RemainingMonitor/releases/download/v0.1.0-beta.1/RemainingMonitor-v0.1.0-beta.1.zip"><img src="preview/download.svg" alt="下载 Windows 便携版 v0.1.0-beta.1" width="310"></a>
</p>

<p align="center">
  公开测试版 · 约 443 KB · 解压即用 · <a href="LICENSE">MIT 开源</a><br>
  <a href="https://github.com/daofeng377/RemainingMonitor/releases/tag/v0.1.0-beta.1">版本说明</a>　·　<a href="https://github.com/daofeng377/RemainingMonitor/issues">反馈问题</a>　·　<a href="#源码与编译">源码与编译</a>
</p>

![余量监控转角小条与展开后的 Codex 消耗记录（示例数据）](preview/overview.png)

## 第一次使用

1. [下载 Windows 便携版 ZIP](https://github.com/daofeng377/RemainingMonitor/releases/download/v0.1.0-beta.1/RemainingMonitor-v0.1.0-beta.1.zip)，解压后双击 `余量监控预览.exe`。当前测试版尚未进行数字签名。
2. 勾选要显示的设备，点「开始使用」。首次启动会优先预选电量较低的外设，最多三台。也可以先点「体验示例」。
3. 把小条拖到屏幕边缘或角落，悬停 1 秒展开。右键「显示项目」可调整顺序。退出时，右键托盘图标选择「彻底退出」。

> 读取真实额度需安装并登录 Windows 版 Codex，再主动启用。仅使用网页版 ChatGPT、命令行工具或 API 密钥无法接入。只看外设电量和日历无需登录。标有「示例」的数值由程序生成。

## 小条上能看什么？

<table>
<tr>
<td width="36%"><img src="preview/month-popup.png" alt="月历中的农历、节假日和调休标记"></td>
<td>

**外设电量**　多台设备共用一个位置，低电量优先。先在 Windows 连接鼠标、耳机、键盘或手柄，再右键「显示项目 → 添加设备…」。能否读取电量取决于设备、连接方式和驱动。[查看兼容性](source/外设兼容性.md)

**额度记录**　外圈表示 5 小时，内圈表示 7 天。展开后悬停查看单个时段的消耗，滚轮翻页，点击标题折叠。虚线表示记录缺失。

**农历与假期**　点击日期打开月历，查看农历、节假日和调休补班。

</td>
</tr>
</table>

## 数据与隐私

设置和额度记录保存在本机 `%LOCALAPPDATA%\RemainingMonitorPreview`。按账号保留 7 天采样和 365 天每日汇总。隐藏额度后停止查询。撤销授权会清除本机公开版所有账号的额度记录和备份。

<details>
<summary>接入 Codex、查询频率与记录保存</summary>

首次启动勾选「Codex 额度」，点击「开始使用」。已有用户右键小条，点击「接入本机 Codex 额度…」确认。再次点击确认后会撤销授权，清除本机公开版所有账号的额度记录与备份。只使用外设或体验示例无需启用。安装应用后可点「重新检测」。

启用后，组件通过 Windows 注册的 Codex 应用启动本地 app-server，使用其当前登录身份联网查询。仅请求账号状态及额度，不读取对话或登录文件内容，只检查登录文件修改时间以识别登录变化，不发送模型任务。桌面客户端无需保持窗口打开。组件不会向项目维护者发送数据。

外圈为 5 小时，内圈为 7 天。按实际返回的周期展示，未支持的周期不会换算成这两个周期。正常约 30 秒刷新一次，失败逐步延长至 5 分钟。内存充足时复用组件自己的读取进程。系统内存使用率达到 80%、可用内存低于 2 GiB 或读取进程工作集达到 160 MiB 时，查完即退出。隐藏额度、隐藏组件或休眠时停止查询并释放读取进程。切换账号后请点「刷新」。确认身份后显示该账号的记录。

启用消耗记录后，按账号在本机保留最近 7 天采样和 365 天每日汇总。旧版已接入的用户可右键选择「启用消耗记录…」。点击「5 小时」查看每 5 分钟的额度降幅，点击「7 天」查看每日已观测消耗，单位是百分点。悬停查看详情，滚轮翻页，点击标题折叠。采样来自已有查询，消费发生时间按观测到变化的时间归入统计。断网、隐藏或重置时不跨缺口计算。虚线表示缺少记录，汇总可能小于实际消耗。

本机配置目录保存授权标记、最近额度和重置时间，以及账号、套餐与工作区信息生成的摘要，未保存原始邮箱。仅当本次可以核对同一身份，才在查询失败时显示最近缓存，数据会变灰并标注上次时间。过了重置时间的周期不再从缓存恢复。真实模式不提供 Token 明细和预测。

</details>

<details>
<summary>反馈问题与隐私注意事项</summary>

右键小条选择「反馈问题…」，也可点异常旁的反馈入口。先查看排查建议和本地摘要，选择问题分类，按需补充说明，再点「复制摘要」。自动生成的字段不含设备原名、账号、额度、路径、日志或截图。请自行检查补充说明，复制后可能受到系统剪贴板同步设置的影响。

反馈入口指向 [RemainingMonitor Issues](https://github.com/daofeng377/RemainingMonitor/issues)。用户主动打开预填页面时，预览内容和补充说明会进入浏览器地址及历史记录并发送至 GitHub。提交 Issue 前仍可编辑或取消。内容过长时请改为复制。

</details>

## 源码与编译

<details>
<summary>展开查看 Windows 编译和打包步骤</summary>

本版已在 Windows 11 64 位环境核对解压、月历开关和布局保存。

想扩展读取方式，请参阅[数据源接入指南](source/数据源接入.md)。公开源码包用于构建便携预览，未包含个人配置和内部验收工具。

解压源码包到有写入权限的 Windows 文件夹，运行 `Build.cmd`。生成的程序位于 `build\余量监控预览.exe`。修改源码后可用同一个命令重新编译。

构建使用 Windows 自带的 .NET Framework C# 编译器和蓝牙接口。也可以在允许执行脚本的 PowerShell 中运行 `.\source\Build.ps1`，用 `-OutputDirectory` 指定输出目录。`Build.cmd` 的执行策略仅应用于它启动的 PowerShell 进程。[Microsoft PowerShell 文档](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_execution_policies)

如需重新生成便携包，可在 PowerShell 中运行以下命令。生成的 ZIP 包含程序、使用说明和许可证。

```powershell
.\source\Package-Preview.ps1 -OutputDirectory .\dist
```

</details>

## 许可证

本源码包中的项目自有代码采用 MIT 许可证。重新分发时请保留原版权和许可声明。[查看许可证](LICENSE)

