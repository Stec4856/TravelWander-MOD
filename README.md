# 旅行：流浪 · TravelWander

植物大战僵尸融合版 Windows 模组，使用 BepInEx IL2CPP。

## 构建与安装

安装 .NET SDK，准备已安装 BepInEx 的游戏目录，先启动一次游戏生成 interop 程序集。游戏及第三方依赖不随仓库分发。

在仓库根目录打开 PowerShell，将示例路径替换为游戏目录：

```powershell
.\build.ps1 -GameDir 'C:\Games\PVZ'
```

编译成功后，关闭游戏，将 `dist/TravelWander.dll` 复制到游戏的 `BepInEx/plugins/` 下。

`src/` 为 C# 源码，`assets/` 为配置和地图图片，`教学模式/` 中两份 JSON 为编译所需的内置教学数据。