# 参与贡献

欢迎提交 Issue 与 Pull Request。较大的改动（新工具、交互变化、新依赖）请先开 Issue 讨论，避免白做。

代码结构与关键实现见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。

## 开发环境

Windows 版使用 C# 和 .NET Framework 4.8 的 Windows Forms，构建方法见 [README](README.md#windows-版)。在 Windows 上运行 `dotnet test windows/Jiemo.Tests -c Release` 可检查选区几何、标注编辑、打码和图像导出。

### macOS

需要 Xcode 16+ 与 [XcodeGen](https://github.com/yonaskolb/XcodeGen)。`project.yml` 是唯一的工程来源，`.xcodeproj` 不入库。

```bash
brew install xcodegen
xcodegen generate
xcodebuild -scheme Jiemo -configuration Debug build
xcodebuild -scheme Jiemo test
```

Debug 版使用独立的 Bundle ID（`io.github.r0exper.jiemo.debug`），和正式版的授权、偏好互不干扰。

`scripts/stress-test.sh` 会用真实截屏跑连续截图、拖动打码等压测并输出耗时与内存，改动截屏、渲染、导出链路时建议跑一遍（终端需要屏幕录制权限）。

## 编码约定

- Swift 6 严格并发，提交前保证零告警
- 注释、文档、提交信息使用中文，标识符使用英文
- 标注模型是值类型，渲染与模型分离；模型内坐标一律为选区内的点（pt），只在导出时乘以屏幕倍率
- 模型、几何、状态机的改动必须附带单元测试
- 覆盖层上不做同步重活：截图在按快捷键时完成，打码结果要缓存
- 覆盖层调试务必保留 `Esc` 退出路径，避免全屏窗口卡住桌面

## 性能要求

- 快捷键到覆盖层可见不超过 150 ms
- 拖动选区、绘制标注保持 60 fps（ProMotion 屏 120 fps）
- 回车到写入剪贴板不超过 100 ms
- 空闲内存不超过 40 MB

## 不接受的改动

- 网络请求、统计、崩溃上报等任何数据收集
- 独立的标注编辑窗口（原地标注是截墨的基本设计）
- 未在 PR 中说明理由的第三方依赖；新增依赖须在 `THIRD_PARTY_NOTICES.md` 附上许可证

功能新增或体验变化时，请同步更新 `README.md`。

## 许可

提交贡献即表示你同意以 [MIT 许可证](LICENSE) 发布你的代码。
