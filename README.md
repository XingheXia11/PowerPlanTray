<div align="center">

<img src="assets/Icons/powerhub-preview.png" width="120" alt="PowerHUB"/>

# PowerHUB

**Windows System & Device Hub** —— 托盘里切换电源计划、查看无线外设电量；PowerHUB 是 PowerPlanTray 的模块化升级版

![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?logo=windows11&logoColor=white)
![Runtime](https://img.shields.io/badge/%E8%BF%90%E8%A1%8C%E5%BA%93-Windows%20%E8%87%AA%E5%B8%A6-5C2D91)
![Memory](https://img.shields.io/badge/%E5%86%85%E5%AD%98-%E6%97%A0%E5%BC%BA%E5%88%B6%E6%B8%85%E7%90%86%E5%BE%AA%E7%8E%AF-lightgrey)
![License](https://img.shields.io/badge/License-MIT-yellow)

🟢 **绿 · 电影 / 影音** &nbsp;&nbsp;|&nbsp;&nbsp; 🔵 **蓝 · 日常 & AI** &nbsp;&nbsp;|&nbsp;&nbsp; 🔴 **红 · 高性能 & 游戏**

<img src="assets/icon-green.png" width="72"/> <img src="assets/icon-blue.png" width="72"/> <img src="assets/icon-red.png" width="72"/>

</div>

---

## ✨ 特性

- **悬浮快速菜单**：右键托盘图标弹出控制中心风格面板，顶部卡片显示品牌与当前档位；电源模式以磁贴平铺、一键切换，当前档整块按档位色（绿/蓝/红）渐变高亮；再次右键或点击面板外收起
- **电量条缓动**：电量变化时进度条平滑过渡到新位置（约 0.3 秒），百分比数字立即更新；面板重建时不播放动画
- **低电量提醒**：设备电量跌破阈值（默认 20%）且未在充电时托盘弹一次气泡提醒；同一设备回升或开始充电后复位，不会重复打扰
- **外设电量**：面板里直接显示迈从（MCHOSE）鼠标与 ATK N9 V2 系列耳机的电量、充电状态与连接方式（2.4 GHz / USB 线缆），休眠时保留上次读数；直接读 2.4G 接收器的 HID 报告，不需要装厂商软件，可与 ATK HUB / M HUB 同时运行
- **设置页**：底部工具条齿轮进入，主题 / 电量监控 / 低电量提醒与阈值 / 刷新间隔 / 保留上次读数 / 显示已断开设备 / 标准 HID 电量都能直接改，改完立即生效并写入 INI；左下「返回」回到主界面
- **内联自启动开关**：面板内直接提供「开机自动启动」开关，无需进入二级页面；切换后回读注册表实际状态，失败会提示
- **主题**：默认跟随 Windows 深浅色模式；面板右上角胶囊可手动在 跟随系统 / 浅色 / 深色 之间轮换；浅灰/石墨两套自绘配色
- **模块化架构**：AppConfig / DeviceManager / BatteryProvider / HidEnumerator / ThemeManager 分层，UI 不直接触碰 HID，新增设备只需补一个 Provider
- **双击直达**：双击托盘图标打开 Windows 电源选项
- **克制的视觉层级**：浅灰画布、白色圆角卡片、清晰字体、细描边与柔和阴影；绿/蓝/红分别表示轻度、均衡与性能档
- **颜色状态化**：图标随激活计划自动变色，不用点开就知道电脑在什么模式
- **智能排序**：菜单按"性能从弱到强"排列，关键词规则可自定义
- **双向同步**：系统里改名、切换、增删计划，几秒内自动跟上
- **轻量常驻**：单进程、无第三方 UI 框架、无后台服务；菜单按需打开，关闭后继续驻留托盘；不含专门的内存清理循环，占用由 .NET Framework / WinForms / Windows 内存管理共同决定
- **绿色便携**：单文件 exe，仅依赖 Windows 自带运行库，Win10 / Win11 开箱即用
- **贴细节**：原生圆角+投影（Win11）、资源管理器重启图标自动恢复、防重复启动、菜单度量与托盘图标都按真实 DPI 出图（16~20px 走简化画法，小尺寸不糊）、欢迎气泡仅首次运行弹一次

## 🚀 快速开始

双击 **`PowerHUB.exe`** 即可运行（仓库里没有 exe 的话，先双击 `build.bat` 编译一个）。首次运行会自动读取旧版 `PowerPlanTray.ini` 并生成新的 `PowerHUB.ini`，旧文件保留作回滚。

> 程序启动后常驻托盘。**右键**点击图标打开快速菜单，双击打开 Windows 电源选项。Win11 默认可能将图标收在任务栏右下角的 **^ 溢出区**。

自己编译：克隆仓库后双击 **`build.bat`**（生成 `PowerHUB.exe`）。使用 Windows 自带的 .NET Framework 编译器，**不需要安装任何 SDK**；`build.cmd` 只是兼容入口，内部调用 `build.bat`。

## ⚡ 一键复刻作者同款三档电源计划（可选）

**双击 `setup_plans.bat`** 即可（或运行下面的命令）：

```powershell
powershell -ExecutionPolicy Bypass -File setup_plans.ps1
```

| 模式 | 处理器状态(AC) | USB/PCIe 省电 | 睡眠(AC) | 适用场景 |
| --- | :---: | :---: | :---: | --- |
| 🟢 电影模式 | 5% ~ 99%（限制睿频） | 开 | 从不 | 看片：风扇安静、播放不中断 |
| 🔵 AI模式 | 5% ~ 99%（限制睿频） | 关 | 从不 | AI 开发：训练/推理长任务不中断 |
| 🔴 游戏模式 | 5% ~ 100%（睿频全开） | 关 | 从不 | CS2 等竞技游戏：峰值性能 |

- **只配置交流电(AC)**：脚本只写 AC 参数，不主动覆盖直流电(DC)。新复制的计划 DC 沿用“平衡”母本，已有计划保留原 DC 值；每项写完回读校验并核对 DC 未被改动
- **三档参数是首轮评估基线，不是普适最优值**：来自特定笔记本环境，处理器代际、厂商 BIOS、电源管理模式、散热设计与 Windows 版本都会影响结果，需实机对比任务耗时、频率/温度趋势、噪声或帧率后再决定是否调整，切勿仅凭参数名称推断性能
- **核心停驻(Park)默认保留系统/“平衡”行为**：不再对三档强制设为 100；仅当高性能档实测确有收益时才考虑显式设值
- **新增 AC 显示器关闭超时**（默认 15 分钟，可在脚本顶部 `$DisplayOffMinAC` 调整）：与系统睡眠分开管理，无人操作时关屏，后台编译/长任务继续运行。**关闭显示器不等于系统睡眠**；合盖动作由 Windows/厂商设置另行控制，本工具不声称能保证合盖后持续运行
- 脚本**幂等**：已存在同名计划只刷新参数，绝不重复创建；不切换你当前正在使用的计划（仅当活动方案本身被更新时重新应用一次）
- **每项写完回读校验**：本机不存在的设置打印“本机不存在”，不当成成功也不中断脚本；任一失败/警告在最后统一汇总
- **无需管理员权限**（电源计划按用户存储）

## 🔧 配置文件

exe 同目录的 `PowerHUB.ini`（首次运行会从旧版 `PowerPlanTray.ini` 迁移）：

```ini
[General]
StartWithWindows=1
Theme=System
Language=zh-CN
DebugLog=0

[Power]
EnablePowerPlan=1
RefreshIntervalMs=3000
WeakWords=电影,办公,节能,省电,低热,低耗,低功耗
MidWords=AI,平衡
StrongWords=游戏,卓越,高性能,极致

[DeviceBattery]
Enabled=1
RefreshInterval=20
ShowDisconnected=1
KeepLastReading=1
StandardHidBattery=0
LowBatteryAlert=1
LowBatteryThreshold=20

[UI]
ShowDeviceBattery=1
ShowPowerPlan=1
```

计划名称命中哪组关键词，就归入哪一档（决定菜单顺序与图标颜色）；`Theme=System/Light/Dark` 控制面板配色；日志在 `%LocalAppData%\PowerHUB\PowerHUB.log`，把 `DebugLog` 设为 `1` 可记录每次 HID 查询。`StandardHidBattery=1` 会额外识别在 HID 描述符里显式声明标准 Battery Strength（Usage Page `0x06` / Usage `0x20`）的设备，默认关闭：只被动读取输入报告，不发送任何报告。`LowBatteryAlert` / `LowBatteryThreshold`（5~50）控制低电量气泡提醒。

运行 `PowerHUB.exe /export-icons` 可重新导出三档 256px 图标到 `assets/`（README 配图）。

## 🔋 外设电量

托盘面板「已连接设备」区域直接向 2.4G 接收器查询，不启动、不依赖厂商驱动软件；所有读取都走 `IBatteryProvider`，失败不会覆盖最后一次有效读数：

| 设备 | 识别方式 | 协议 |
| --- | --- | --- |
| 迈从 MCHOSE 鼠标 | 接收器 VID `5253`（如 A7 Pro，PID `1020`） | 厂商集合 `FF01:0001`，feature report `0x12`/`0x11`，负载取反；读电量与充电位，走线时显示「USB 线缆」 |
| ATK N9 V2 系列耳机 | `373B:1262` / `12D4` / `12D6` | 厂商集合 `FF90:0001`，写 `55 65 01`，回包 `55 65 LL SS`（电池/充电/满电） |
| 标准 HID 电量设备（实验，默认关闭） | 描述符里声明 Battery Strength（`0x06`/`0x20`） | 只读输入报告 + `HidP_GetUsageValue`，不发送任何报告 |

- 后台线程轮询（默认 20 秒），UI 不阻塞；鼠标休眠、耳机关机、断开、接收器拔出分别显示为「已休眠 / 设备已关机 / 设备已断开 / 接收器已拔出」，并保留最后一次有效电量
- 设备身份按 HID 接口 Instance ID 区分，同型号两只接收器会显示成两行，重名自动加 `#2`
- 托盘提示同步显示，例如：`电源计划：AI模式 · 鼠标 98% · 耳机 30%`
- 只识别上表协议；其他品牌/型号的接收器不会被探测，也不会打扰（开启 `StandardHidBattery` 后也只读标准电量字段，不发指令）
- 与厂商软件共存已实测（ATK HUB 服务运行时仍可读取）

## 🔭 暂未支持（有意为之）

- **BLE 蓝牙外设电量**：需要 `BluetoothGATTGetCharacteristicValue` 一族结构体（`BTH_LE_GATT_*`）与真实 BLE 设备实测对齐后才能上线；没有硬件验证过的原生结构体代码不进主程序。计划：先用只读探针在真实设备上确认结构体布局与电量特征（Battery Service `0x180F` / Battery Level `0x2A19`），再实现默认关闭的 Provider
- **更多品牌 2.4G 接收器**：每个厂商都有私有协议，需要拿到协议样本（抓包或厂商文档）并实机验证后才能加 Provider；本项目不盲发未知 HID 指令。新增方式不变：在 `Devices/` 下实现 `IBatteryProvider`，并在 `DeviceManager` 注册

## 🧹 关于内存占用

纯 WinForms + 系统电源 API（无第三方依赖），进程本身很轻。程序**不包含专门的内存清理循环**（不做定时 GC、`EmptyWorkingSet` 或 `SetProcessWorkingSetSize` 强制修剪）：实际占用由 .NET Framework、WinForms 和 Windows 内存管理共同决定，任务管理器里的工作集数值会随系统调度波动，属正常现象。这里不把单次工作集数值当作优化目标，关注点是长时间空闲下无持续增长、无明显唤醒开销。

## ❓ 常见问题

<details>
<summary><b>托盘里找不到图标？</b></summary>
Win11 默认把新图标收进任务栏右下角的 ^ 溢出区。想常驻显示：任务栏设置 → 其他系统托盘图标 → PowerHUB → 开。
</details>

<details>
<summary><b>切换了计划但感觉没效果？</b></summary>
工具只负责"激活"计划，计划参数本身需要配置过才有意义——运行 <code>setup_plans.ps1</code> 一键配置，或在控制面板手动调整。
</details>

<details>
<summary><b>外设电量不显示或显示“已休眠”？</b></summary>
只有接收器插着、设备配对且开机时才能读到实时值；设备休眠/关机时沿用上次读数并标注「已休眠」。开机后从未读到过的设备不会显示，唤醒设备后一个轮询周期（默认 20 秒）内出现。若型号不在上面的支持列表，需要在 <code>Devices/</code> 里新增一个 Provider 并实现对应协议。
</details>

<details>
<summary><b>笔记本玩游戏帧数不稳？</b></summary>
插电 + 厂商控制中心风扇拉满 + Windows 设置 → 屏幕 → 显示卡 里把游戏指定为"高性能 GPU"（双显卡机型默认可能走核显）。
</details>

## 📦 目录结构

```
PowerPlanTray/                 （本地目录名保留；GitHub 仓库已更名 PowerHUB）
├── PowerHUB.cs                主程序：托盘、菜单、电源计划切换与 UI
├── Core/
│   ├── AppModels.cs           电源计划 / 设备 / 电量数据模型
│   ├── AppConfig.cs           新版 INI + 旧版兼容迁移
│   ├── DeviceManager.cs       后台轮询、状态合并、重名处理
│   └── Migration.cs           旧版进程 / 自启动迁移
├── Devices/
│   ├── NativeHid.cs           Win32 HID / SetupAPI P/Invoke
│   ├── HidDevice.cs           SafeHandle + Overlapped 读写
│   ├── HidEnumerator.cs       HID 集合枚举与身份识别
│   ├── HidBatteryCap.cs       HIDP_VALUE_CAPS 偏移读取与标准电量字段定位
│   ├── BatteryProvider.cs     Provider 接口
│   ├── MchoseBatteryProvider.cs
│   ├── AtkBatteryProvider.cs
│   └── StandardHidBatteryProvider.cs   标准 Battery Strength（默认关闭）
├── UI/ThemeManager.cs         深浅色主题与调色板
├── Utils/                     Logger / IniHelper
├── Tests/                     硬件冒烟测试、UI 预览、图标生成、HID 描述符探针
├── build.bat                  一键编译（输出 PowerHUB.exe）
├── assets/Icons/powerhub.ico  PowerHUB 图标
├── PowerPlanTray.cs           旧版主程序源码（仅回滚参考，不参与编译）
├── DeviceBattery.cs           旧版电量实现（仅回滚参考，不参与编译）
├── PowerPlanTray.exe          旧版可执行文件（用于迁移检测与回滚）
├── PowerPlanTray.ini          旧版配置（迁移后保留）
└── setup_plans.ps1            可选：一键创建三档电源计划
```

## 🔁 迁移与回滚

- 首次运行 `PowerHUB.exe` 会迁移旧版 `PowerPlanTray.ini` 到 `PowerHUB.ini`，旧文件不删除
- 若注册表里有旧版 `PowerPlanTray` 自启动项，会改写为 `PowerHUB` 并在确认成功后删除旧值
- 同目录发现旧版 `PowerPlanTray.exe` 进程时会先尝试优雅关闭，2 秒后仍存活才结束进程
- 回滚：退出 PowerHUB，运行目录里的 `PowerPlanTray.exe` 即可；源码与配置都在备份 zip `D:\Tools\PowerPlanTray_Backup_*.zip` 中

## 卸载

右键托盘图标 → 快速菜单「退出」；勾选过"开机自动启动"先关闭；删除文件夹即可。

## License

[MIT](LICENSE)
