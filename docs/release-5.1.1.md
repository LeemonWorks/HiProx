# HiProx 5.1.1 · 看清测速进度，按需重测

**Windows x64** · [统一安装包](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.1/HiProx-Setup.exe) · [SHA-256](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.1/SHA256SUMS)

- **设置了 12，为什么只跑 2 条？** 进度现在区分实际并发和设置上限。普通线路测延迟时，少数超时不会把整批拖到 2 条并发。弱网仍会降速，Hysteria2 同时最多测 2 条，复核最多 2 条，下载逐条进行。
- **不用整批重来。** 打开上次测速结果，可继续未完成的线路，或只重测失败、部分成功和样本不足的线路。查看单条结果时可见本轮延迟、下载估速及可用的测速源或错误信息。修复多选测速结果区按钮重叠。
- **订阅改名后保留个人设置。** 连接配置可唯一匹配时，线路备注、收藏和排除设置跟随新名称。遇到歧义时不猜测归属。

从 5.1.0 升级，直接运行安装包即可。向导会退出并重新打开客户端，连接会短暂中断。静默升级请先退出客户端，再运行 `HiProx-Setup.exe /S`。安装包未签名，请使用本页 SHA256SUMS 校验。下载测速消耗被测线路流量。

## English

- **See how many probes are running.** The queue distinguishes actual concurrency from the configured ceiling. A few timeouts no longer slow an entire batch of ordinary routes to two probes. Weak networks can still reduce concurrency. Hysteria2 probes and rechecks each have a limit of two. Downloads run one at a time.
- **Retry only what needs attention.** Open the last results to resume unfinished routes or retry failed, partial and insufficient samples. Inspect latency, estimated speed and available source or error details for that run. Result buttons no longer overlap.
- **Keep preferences after a rename.** When a subscription changes a route name, HiProx carries over notes, favorites and exclusions only if the connection can be matched unambiguously.

Run the installer to upgrade from 5.1.0. The wizard restarts the client, briefly interrupting connections. For silent upgrades, exit HiProx first and run `HiProx-Setup.exe /S`. Verify the unsigned installer against this release’s SHA256SUMS. Download tests consume traffic on the tested routes.
