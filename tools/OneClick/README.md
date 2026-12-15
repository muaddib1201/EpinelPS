# NIKKE-OneClick

Windows 窗口程序：一键启动本地服，或恢复官服。放在 `.tools\oneclick\`，从根目录的 `NIKKE-OneClick.lnk` 打开。

## 切换时做什么

| | 本地服 | 官服 |
| --- | --- | --- |
| 客户端 | 换入本地那套（启动器最高 0.0.6.858，带补丁） | 换入官方那套（不带任何改动，可自行更新） |
| hosts | 写入游戏域名，指向 `gameconfig.json` 的 `ListenAddress` | 删除自己写的记录，其他行不动 |
| 根证书 | 安装 `myCA.pem` | 移除 |
| 服务端 | 点“启动本地服”时重启并等待就绪；“只切换，不启动”只在没运行时启动 | 不动 |

切换只弹一次管理员确认。每次切换后都会核对结果，失败就恢复到切换前。游戏或启动器在运行时不允许切换。

重启只针对 `Server and Server selector` 里的服务端。若正在运行的是另一个文件夹里的服务端（例如竞技场校准服务器），
会保留它并在“本地服”一行显示文件夹名；关掉它后再点“启动本地服”就回到正常服务端。正在部署更新时不会重启。

## 两套客户端

正在用的一套在 `Clients\NIKKE`，另一套停放在 `Clients\NIKKE\profile-local` 或 `profile-official`。
切换只是移动 `Launcher`、`NIKKE`、`sail_files`、`.tiny_cache` 四个文件夹；约 28 GB 的 `Unity` 资源两边共用。
不要手动删除或改名停放的文件夹。

- 官方启动器 0.0.6.903 起不接受本地证书，所以本地那套固定用 858。它若被升级，会用 `backup\launcher-0.0.6.858-official-files` 恢复。
- 服务端升级后，只要官方那套已是同一版本，下次启动本地服会自动用它更新本地客户端；旧版留在 `backup\oneclick`。

## 排查

- 日志：`.tools\oneclick\logs`。切换前的 hosts：`backup\oneclick\hosts.before-last-switch`。
- 只读检查：`NIKKE-OneClick.exe --status`。
- 游戏提示 “Login failed, please login from launcher again.”：先看“加速器”一行。UU 加速 NIKKE 时会把域名改回官服。

## 构建与测试

```powershell
dotnet publish tools/OneClick/OneClick.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o <输出目录>
```

回归测试是 `tests/OneClickRegression`，用模拟的客户端目录运行真实的切换代码，不接触系统设置。
Debug 构建的 `--render <目录>` 可把界面画成图片，不显示窗口。
