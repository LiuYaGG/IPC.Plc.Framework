# IPC.Plc.Framework

Windows 上的 .NET Framework 4.8 工业设备通信库。一个管理器可以同时管理多台设备，按设备、分组、点位设置采集周期，提供批量读取、设备重连、坏点隔离与恢复、按设备排队写入和采样通知。

通信、调度和缓存均在调用程序的进程内完成，无需启动网关、Web API、工作进程或数据库。运行编译好的上位机无需安装 .NET 8 或 .NET 10。厂商 SDK、OPC 服务器、串口和路由等驱动自身的运行条件仍需满足。

## 在已有项目中使用

1. 将 WinForms、WPF 或控制台应用的目标框架设为 **.NET Framework 4.8**。
2. 使用本地包时，在 Visual Studio 的“工具 → 选项 → NuGet 包管理器 → 程序包源”添加 `artifacts\packages` 所在的目录。保留 nuget.org 或包含第三方依赖的内部镜像。首次还原需要能获取这些依赖。
3. 在应用项目上右键“管理 NuGet 程序包”，选择“全部”源，搜索并安装 **IPC.Plc.Framework**。推荐使用 PackageReference。也可直接引用 `src\IPC.Plc.Framework.csproj`。两种方式选一种。
4. 启用应用的自动绑定重定向，构建后整个复制输出目录，包括应用配置和依赖 DLL。同一项目中避免混用 IPC.Plc.Core 的原有通信程序集。
5. 需要图形调试时，打开同级目录 `IPCClient.Framework\IPCClient.Framework.sln`。调试工具使用项目引用，包含通信库项目，支持 WinForms 设计器。

## 不接现场设备也能试用

在 .NET Framework 4.8 控制台应用中替换 Program.cs。此示例兼容 C# 7.3，在进程内创建虚拟 PLC，只向本地虚拟点写值。

```csharp
using System;
using System.Threading.Tasks;
using IPC.Plc.Framework;

internal static class Program
{
    private static async Task Main()
    {
        using (var manager = new PlcManager())
        {
            var plc = manager.AddVirtualPlc("本机测试");
            plc.ScanRateMs = 1000;
            var line = plc.AddGroup("产线", 500);
            var count = line.AddTag<int>("产量", "D0");
            line.AddTag<bool>("运行", "M0", scanRateMs: 200);

            manager.TagSampled += (sender, e) =>
                Console.WriteLine($"{e.Timestamp:HH:mm:ss.fff} {e.TagName} = {e.Value} [{e.Quality}]");

            await manager.StartAsync();
            await Task.Delay(1000);
            var result = await count.WriteAsync(123);
            if (!result.Success) Console.WriteLine(result.Error);
            await Task.Delay(1500);

            int value;
            if (count.TryGetValue<int>(out value)) Console.WriteLine("缓存值 " + value);
            await manager.StopAsync();
        }
    }
}
```

## 接入现场设备

下列代码只演示注册，接入前需要按现场配置核对 IP、端口、机架、槽位、站号、点位地址和类型。现场监控建议显式设置只读权限。

```csharp
using IPC.Plc.Framework;
using IPC.Runtime.Configuration;

// 在窗体字段中保留 manager，窗体关闭时等待 StopAsync 并释放。
var manager = new PlcManager();
var s7 = manager.AddSiemensS7("西门子", "192.168.1.10", port: 102, rack: 0, slot: 1);
var group = s7.AddGroup("工位一", 500);
var temperature = group.AddTag<float>("温度", "DB1.DBD4", access: TagAccessMode.ReadOnly);
var mc = manager.AddMitsubishiMc("三菱", "192.168.1.20", 5000);
mc.AddTag<short>("数量", "D0", access: TagAccessMode.ReadOnly);
var meter = manager.AddModbusTcp("电表", "192.168.1.30", 502, unitId: 1);
meter.AddTag<ushort>("累计量", "40001", access: TagAccessMode.ReadOnly);
await manager.StartAsync();
```

## 使用要点

- 启动后在后台连接和采样。`StartAsync` 返回代表已启动调度，首个有效值需要通过事件或 `TryGetValue<T>` 确认。
- 设备周期默认 1000 毫秒。点位优先于分组，分组优先于设备。点位或分组周期为 0 时向上继承。非零周期范围为 100 至 86400000 毫秒。订阅型驱动按数据源的更新频率工作。
- `TagSampled` 提供采样和质量更新。`TagValueChanged` 报告值、质量或隔离状态变化。事件在后台线程运行，修改 WinForms 控件请使用 BeginInvoke。大量点位建议用 UI 定时器刷新可见行，避免为每个样本投递一次 UI 消息。
- 查看 `plc.Status`、`tag.Snapshot.Quality`、`LastError`、`IsIsolated` 和 `manager.DroppedNotifications`。通知队列有容量上限，慢回调可能丢通知，实时缓存仍会更新。
- 使用 `AddTag`、`RemoveTag`、`AddGroup`、`RemoveGroup`、`RemoveDevice` 或修改 `Enabled` 后，统一调用 `await manager.ApplyAsync()`。串行提交配置修改，避免修改过程中并发提交。
- 支持布尔、整数、浮点、字符串与一维布尔或数值数组。数组和字符串需按实际容量填写 length。byte 映射 Byte，sbyte 映射 Int8，USINT 可用显式 PlcDataType.UInt8。具体能力取决于协议。
- 现场写入使用点位的 `WriteAsync`，核对点位权限和实际地址。通信超时后，设备可能已收到指令。先回读确认结果，避免重复操作。
- 客户端使用 13 个设备分类。详见[64 项驱动清单](驱动清单.md)。包含 FANUC HMI，不包含 DNP3、EtherCAT CoE、PROFINET cifX 或 FANUC FOCAS。
- 外部插件须提供可被 .NET Framework 4.8 加载的程序集。取消注册会移除驱动入口并解绑依赖解析，CLR 会保留已加载代码直到应用域退出。更新外部插件建议停止相关设备并重启宿主。

## 构建与打包

从源码编译需安装 .NET Framework 4.8 开发人员包及 .NET 10 SDK。仓库固定使用 SDK 10 和现代 C# 编译器，生成的目标为 net48。使用 Visual Studio 2026 打开 `IPC.Plc.Framework.sln`，还原包后可生成 Release。也可以在 PowerShell 运行 `.\打包.ps1`，输出在 `artifacts\packages`。离线部署前请在联网的开发机完成包还原和客户端构建。

本项目独立维护。使用本机 COM 或原生组件时，宿主进程需选择对应的 x86 或 x64 架构。项目按 Apache-2.0 授权，第三方依赖按各自许可证分发。

## 三菱 1E 和西门子字符串

- 三菱 MC 1E 支持 TCP、UDP。默认使用 Binary，ASCII 模式可在启动前设置 `device.Connection.DriverOptionsJson = "{\"mcDataCode\":\"ASCII\"}";`。
- 西门子 S7 的 STRING 单读、批读都只返回配置长度以内的内容。例如 PLC 的容量为 254、当前长度为 31、客户端配置为 30 时，返回前 30 个字节。空头仍返回空串。当前长度超过 PLC 自身容量、有效数据不足等错误仍会被报告。写入规则保持不变。

## 日期和时间

以下类型均为标量。可用 `PlcTemporal.Supports(protocol, type, device.Connection)` 检查设备配置是否支持指定的时间类型。

| 驱动 | 支持的 PlcDataType | 配置和精度 |
| --- | --- | --- |
| Siemens S7 | Date、TimeOfDay、DateTime、Time，S7-1500 还支持 LongTime | DateTime 默认在 S7-300/400 使用 8 字节 DT，在 S7-1200/1500 使用 12 字节 DTL。可用 DateTimeFormat 指定 Auto、DT 或 DTL。 |
| Rockwell Logix | Time、LongTime、DateTime | ControllerFamily 选择 5580、5380、5480 或 5590，FirmwareMajor 填实际固件主版本，至少为 34。TIME 和 DT 使用微秒，LTIME 使用纳秒。 |
| 三菱 MC 3E/4E | Time | 有符号 32 位毫秒 |
| OPC UA、OPC DA | DateTime | 节点须为日期时间类型 |
| Virtual PLC | Date、TimeOfDay、DateTime、Time、LongTime | 支持本地读写验证 |

```csharp
var s7 = manager.AddSiemensS7("S7", "192.168.1.10");
s7.Connection.DriverOptionsJson = "{\"controllerProfile\":\"S7-1500\",\"DateTimeFormat\":\"DTL\"}";
var clock = s7.AddTag("时钟", "DB1.DBB0", PlcDataType.DateTime);
var ab = manager.AddRockwellCip("AB", "192.168.1.11");
ab.Connection.DriverOptionsJson = "{\"controllerProfile\":\"Logix\",\"ControllerFamily\":\"5580\",\"FirmwareMajor\":34}";
var duration = ab.AddTag<TimeSpan>("周期", "CycleTime");
```

`AddTag<DateTime>` 和 `AddTag<TimeSpan>` 分别映射到 DateTime 和 Time。日期文本可写为 `2024-02-29`，时长可写为 `-00:00:00.125`。使用数字时，Time 和 TimeOfDay 的单位为毫秒，LongTime 的单位为纳秒。无法精确转换为 .NET 时间类型时，可用 `GetValue<string>()` 保留纳秒精度。

## 批量写入与通信确认

在同一个已启动的 PlcManager 实例中注册可写点位后，可以一次提交多个点位。

    var results = await manager.WriteManyAsync((speed, (short)120), (running, true));
    foreach (var result in results)
    {
        Console.WriteLine($"{result.Outcome} {result.Error}");
        if (result.ReadBackSucceeded) Console.WriteLine(result.ReadBackValue);
    }

- 同一设备的相邻请求会在协议允许的范围内合并。Modbus TCP/UDP/RTU/ASCII、三菱 MC 1E/3E/4E 和 FX、Q/L 串口、S7、欧姆龙 FINS、基恩士 KV、永宏 FACON、松下 MEWTOCOL-COM 支持按地址合并。
- 汇川 Easy、信捷 XD/XL 内部协议、丰炜 VS、LS XGT、Azbil CPL、松下 MEWTOCOL-DAT 字区、富士 SPH、GE SRTP、安川 MEMOBUS、TOYOPUC、横河 FA-M3 仅在合并结果等价于一次合法的同类型数组写入时合并。
- Logix CIP 使用 Multiple Service Packet，倍福 ADS 使用 Sum Write，OPC UA 使用多节点 Write。
- 不补写地址间隙。无法合并的请求和需要逐项授权的写入沿用单点流程。结果按输入顺序返回，允许部分成功。发送后不会自动拆分重发，也不提供跨点事务或自动回滚。
- 写入可以传入 `CancellationToken`，例如 `await manager.WriteManyAsync(token, (speed, (short)120), (running, true))` 或 `await speed.WriteAsync((short)120, token)`。取消后未发送的项返回 Canceled，已确认的项保留 Accepted，回读被取消时 ReadBackSucceeded 为 false。同步驱动可能需要等待当前 I/O 返回。
- `StartAsync(token)` 和 `ApplyAsync(token)` 支持在等待及准备配置时取消。配置进入引擎后会完成本次应用。`StopAsync(token)` 支持取消等待，开始停机后会完成资源清理。
- WriteAsync 与 WriteManyAsync 都返回写入结果。Accepted 表示驱动接受了写入，ReadBackSucceeded 表示取得了有效回读值。需要确认实际控制效果时，请核对 ReadBackValue。请求已发出但未收到确认时，默认 Success=true、Outcome=Unknown，未回读，不能据此确认已执行。明确拒绝、未发出和无法判明是否已发出的失败不会按成功处理。请核对现场状态，避免重复执行。
- OPC UA 点位必须匹配实际数据类型。String 的 length 为范围上限，偏移从 0 开始，写入仅修改输入字符覆盖的范围，拒绝空值和超长输入。服务器需要支持 IndexRange。ByteArray 写入前读取节点数据类型以区分 ByteString 和 Byte 数组。
- OPC UA 通过设备连接参数 OpcUaQueueSize 设置每个监控项的请求队列长度，默认 16，范围 1 至 1024。服务器可调整实际队列和采样间隔。短于采样间隔的脉冲应在设备端锁存或计数。
- MQTT 周期上报默认 60 秒过期。仅变化上报的场景，可在 DriverOptionsJson 中显式设置 mqttMaxValueAgeSeconds 为 0 以关闭过期检查。
- 使用数值标量时请直接填写最终地址。Modbus RTU、ASCII 从站号为 1 至 247，TCP、UDP 若需使用其他有效单元标识，请显式设置 modbusUnitId。
