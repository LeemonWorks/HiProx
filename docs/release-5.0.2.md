# HiProx 5.0.2

## 简体中文

- 快速测速在两次延迟接近时提前完成。波动较大的线路会补测，连续无响应时最多尝试四次主测试地址。
- 多选测速有线路测通即可尝试下载，遇到参考值会继续寻找有效结果。弱网采样按传输进度延长。智能测速将可重试的失败移到队尾，传输长时间停顿或速率变化过大时标为参考值。新增基准测速，可用同一来源对比延迟、首次响应和下载速度。低置信读数仅供参考。
- 新版本会在主窗口和设置页显示。自动检查在启动时及每小时运行，可在设置中关闭。已有用户保留原开关。下载后需要确认才会重启安装。
- 安装包新增 /S 静默模式。请先退出 HiProx。静默升级沿用安装目录和设置，完成后不会启动客户端。

## English

- Quick tests finish early when two latency readings agree. Unstable results get another sample. Routes with no response get up to four primary checks.
- Multi-route tests start downloading as soon as a route responds and keep looking for a reliable result. Slow transfers get more sampling time. Smart tests defer retries and flag long stalls or large changes in throughput. Benchmark mode uses one source to compare latency, first response and download speed. Low-confidence readings are for reference only.
- Update notices appear in the main window and Settings. Automatic checks run at startup and hourly. Your existing preference is preserved. Restarting to install still requires confirmation.
- The installer supports silent setup with /S. Exit HiProx first. Silent upgrades preserve the installation folder and settings and leave the app closed.
