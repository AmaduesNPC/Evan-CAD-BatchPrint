# Build

在 Windows x64 安装 .NET 10 SDK，并按目标 CAD 版本安装所需运行时。NuGet 恢复需要网络；也可使用合法安装的 AutoCAD API 程序集。项目不分发 CAD 厂商 DLL。

- AutoCAD 2027：dotnet build Evan.csproj -c Release -p:CadDir="C:\Path\To\AutoCAD 2027" -o build\ACAD2027
- AutoCAD 2024：dotnet build Evan.csproj -c Release -p:CadFramework=net48 -p:CadApiVersion=24.3.0 -o build\ACAD2024
- 浩辰 2026：dotnet build ports\GstarCAD2026\Evan.csproj -c Release -o build\GstarCAD2026
- 中望 2026：dotnet build ports\ZWCAD2026\Evan.csproj -c Release -o build\ZWCAD2026
- 无 CAD 几何回归：dotnet run --project tests\Geometry\Test.csproj -c Release

运行 scripts\Build.ps1 -Acad2027Dir "C:\Path\To\AutoCAD 2027" 构建所有目标；再运行 scripts\Pack.ps1 生成 AutoCAD 安装器及浩辰/中望测试包。
编译时使用本机 .NET Framework csc.exe 创建 Windows x64 安装程序；安装程序只安装 Evan。关闭 CAD 后执行。浩辰/中望的测试包可解压后从 CAD 的 NETLOAD 命令加载对应 Evan.dll。
项目通过 API 包编译不等于已在真实 CAD 版本中验证。不要将测试版标为稳定版。


打印几何数值回归：dotnet run --project tests\PlotGeometry\Test.csproj -c Release
