# 参与贡献

请先说明可复现的问题、期望行为和影响范围。使用示例配置，提交前检查差异、提交邮箱、截图和路径。提交者需有权按项目 [GPL-3.0-only](LICENSE) 条款提供所贡献的自有代码。引入第三方文件请一并列出来源、版本、版权和许可。

## 本地检查

在 Windows x64 上按照[构建说明](docs/SOURCES.md)准备依赖。前端检查可单独执行。

    node bundle.cjs
    node --test view-test.cjs rules-test.cjs udp-risk-test.cjs

切换运行时后分别还原锁文件。在可丢弃的测试环境中使用以下命令生成测试副本，兼容构建将 Legacy 改为 true 并另选输出目录。

    dotnet restore HiProx.csproj -p:Legacy=false --locked-mode
    dotnet build HiProx.csproj -c Release --no-restore -p:Legacy=false -p:EnableChecks=true -o bin/qa
    cd bin/qa
    .\HiProx.exe --test

测试副本会启动本地测试服务与内核。检查退出码和 checks/result.txt。不要将测试副本分发给用户。安装向导自检可在打包后向 installer/pack.ps1 传入 -Verify、-Version、-Work 和 -WebBootstrapper，在生成的 verify 目录中运行 HiProxWizard.exe --verify。

## 提交前

说明变更、测试结果和没有覆盖的场景。不要提交本机配置、二进制安装包或签名材料。第三方输入变化时同步更新 INPUTS.sha256、来源说明和程序内许可。发布前在干净环境验证安装、升级与卸载，确保源码、内核对应源码、许可证和校验文件与安装包同时可获取。
