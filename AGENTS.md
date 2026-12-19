# BiliAwA UI conventions

- **所有展开/折叠交互都必须带平滑动画**（评论长文、置顶评论、简介、合集、设置区域及以后新增的任何展开控件），不要瞬间显示/隐藏，也不需要用户每次提醒。
- 动画实现优先复用项目现有做法：外层 clip 容器 `overflow: hidden`，保留内容常驻，用 `Root.Clock.Schedule` 逐帧 `SetStyleOverride("height", ...)` 做高度过渡（约 220–280ms，ease-out cubic，约 15ms/帧）；不要逐帧改 `State` 或重建内容。
- 必须尊重 `AppState.Settings.Value.Motion`：关闭动效时直接切换，不播放过渡。
- 可参考 `UI/Components/VideoDescription.awaui`（视频简介）与 `UI/Components/CommentList.awaui`（置顶评论）的 `AnimatePin` 实现。
- **CDN 检查必须独立可用**：设置页的 CDN 测速不能要求用户先打开某个视频；没有可用视频上下文时应自行解析一个公开可播放视频的 bvid + cid 来获取样本 URL。需要验证播放时也自行挑选公开视频测试，不要让用户提供。
