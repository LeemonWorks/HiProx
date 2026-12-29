# HiProx Core 1.2.3

HiProx 的 Windows x64 内核基于 [MetaCubeX/Mihomo v1.19.33](https://github.com/MetaCubeX/mihomo/tree/3f27ef39f8c96bbfbc8b0b9bb10f5c9ef60149d8)。保留上游著作权及 GPL v3 许可。此目录中的上游 README、Makefile 和工作流仅作上游参考。HiProx 发行构建使用 build-hiprox.ps1。

## 2026-12-29 的修改

Windows 智能 DNS 在 TUN 下通过内核探测真实 DNS 应答，再沿对应出站完成 TLS 校验。国外组在规则和全局模式沿主线路代理验证，直连模式仍走直连。

## 2026-12-22 的修改

显式解析器验证请求在 /dns/query 中同时设置 hiprox-resolver 和 fresh=1，可跳过本地应答缓存。正常解析继续使用缓存。构建脚本同时生成只接收本地转发参数的 HiProxService.exe，服务校验配套内核的 SHA-256。两个文件必须一起构建和更新。

## 2026-12-17 的修改

1.2.1 在 hub/route/dns.go 中支持按解析器复核，并在 transport/anytls/session 中先注册关闭回调再交付流，修复关闭与会话复用的竞态。

1.2.0 修改 adapter/outbound/hysteria2.go、transport/anytls/session/session.go 和 stream.go。QUIC 流创建遇到空闲超时、无状态重置或流上限时至多重试一次。AnyTLS 按流编号核对确认帧，复用会话等待时间根据已确认的耗时在 3–8 秒内调整。

1.1.0 修改 transport/anytls/session/client.go，复用会话开流失败且请求仍有效时，尝试一次新建会话。不会重发已交付的流。

LeemonWorks 修改了 component/dialer/dialer.go 的竞争拨号取消和双栈回退计时，dns/resolver.go 的过期刷新并发，tunnel/connection.go 的 UDP 地址映射键，以及 tunnel/statistic/manager.go 和 hub/route/connections.go 的连接摘要。adapter/adapter.go、constant/version.go 和 hub/route/proxies.go 增加单次测速状态核验。各包下的 hiprox_test.go 为本分支测试。

控制接口保留本机鉴权。GET /connections?summary=1 仅返回 count、uploadTotal 和 downloadTotal；默认完整快照保持兼容。延迟接口使用 strict=1 时把不符合 expected 的 HTTP 响应作为失败，减少第二次查询及两次查询间的状态竞争。

## 构建

在此目录执行 PowerShell 7 命令 ./build-hiprox.ps1 -Test。输出 dist/mihomo.exe 和 dist/HiProxService.exe。运行 mihomo.exe -v 应包含 HiProx-Core-1.2.3+Mihomo-1.19.33。

工具链使用 [MetaCubeX Go](https://github.com/MetaCubeX/go/releases/tag/build) 的 go1.26.windows-amd64.zip，版本 go1.26.12，SHA-256 为 B35D43E1DF1B351B404821565A699F2A37DF2534C224956B947FE1FC2DBD1D77。上游可能替换同名资产。可用 -ToolchainZip 指定本地相同归档。构建脚本核验工具链和模块，依赖版本见 go.mod 和 go.sum。

微基准可执行 go test -tags with_gvisor -run '^TestHiProx' -bench '^BenchmarkHiProx' -benchmem ./component/dialer ./dns ./tunnel ./tunnel/statistic。基准只测对应操作的耗时和分配量。
