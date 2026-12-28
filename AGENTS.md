# BiliAwA UI conventions

- **所有展开/折叠交互都必须带平滑动画**（评论长文、置顶评论、简介、合集、设置区域及以后新增的任何展开控件），不要瞬间显示/隐藏，也不需要用户每次提醒。
- 动画实现优先复用项目现有做法：外层 clip 容器 `overflow: hidden`，保留内容常驻，用 `Root.Clock.Schedule` 逐帧 `SetStyleOverride("height", ...)` 做高度过渡（约 220–280ms，ease-out cubic，约 15ms/帧）；不要逐帧改 `State` 或重建内容。
- 必须尊重 `AppState.Settings.Value.Motion`：关闭动效时直接切换，不播放过渡。
- 可参考 `UI/Components/VideoDescription.awaui`（视频简介）与 `UI/Components/CommentList.awaui`（置顶评论）的 `AnimatePin` 实现。
- **所有单选按钮组（分段选择 `.seg`、标签栏 `.tabs`、筛选条等）都必须带滑动选中动画**：复用 `UI/Components/TabGlide.awaui`，把 `<TabGlide />` 作为单选组容器的最后一个子元素（参考 `Tabs.awaui`、`SettingsForm.awaui` 的 `.seg`），不要只切换选中按钮的背景色；以后新增的任何单选/标签组都要这样写，并尊重 `Motion` 设置（关闭动效时直接切换）。
- **CDN 检查必须独立可用**：设置页的 CDN 测速不能要求用户先打开某个视频；没有可用视频上下文时应自行解析一个公开可播放视频的 bvid + cid 来获取样本 URL。需要验证播放时也自行挑选公开视频测试，不要让用户提供。
- **所有搜索框都必须带清除按钮**（顶部搜索框、我的页搜索、动态页「搜索关注的人」以及以后新增的任何搜索框）；输入有内容时显示，点击只清空输入，不跳转也不改变页面布局。顶部搜索框空闲（未展开）时清除不要重新聚焦，以免把搜索框滑到中间展开。
- **所有会被截断的文本都必须带提示文字**（单行 `text-overflow: ellipsis`、多行 `line-clamp`、被限宽省略的标题/名称/简介等，含以后新增的）：悬停时显示完整内容。单行文本直接在元素/所在可交互项上加 `title="完整文本"`；多行 clamp（如推荐栏 `.rl-title`）参考 `VideoTile` 的 `rl-title-tip` 自定义 tooltip，测到确实截断时才显示完整文本。
- **滚动条统一用 AwAUI 原生叠加滚动条**（含以后新增的所有可滚动区域）：静止时淡出隐藏，滚动时或鼠标移到滚动条区域时显示并在悬停时加粗。全局样式保持 `scrollbar-width: auto`（不要用 `thin`，`thin` 不会在悬停时加粗，也不要全局 `scrollbar-width: none` 把它藏掉）；需要让内容与滚动条之间留出间隔时给滚动容器加 `padding-right`（如动态列表 `.dyn-list` 的 16px）。**例外：我的（`.route-mine`）、设置（`.route-settings`）、播放页（`.route-video`、直播间的 `.live-page`）不显示任何滚动条**（含其内部滚动区和浮层）。只有纯横向条、明确不需要滚动条的区域才单独设 `scrollbar-width: none`。不要自己画常驻滚动条。
- **所有代码都必须支持 NativeAOT**：不能用运行时反射（`GetMethod`/`Activator.CreateInstance`/`Assembly.Load` 等）或反射式 `System.Text.Json` 泛型重载；JSON 一律用源生成 `JsonSerializerContext`（`JsonText.Quote`、`JsonTypeInfo` 重载，或 `(JsonNode)`/`(string)` 强制转换走非泛型 `JsonArray.Add`）。合并/推送前运行 `dotnet publish -c Release -r win-x64 --self-contained -p:PublishAot=true -p:StripSymbols=true -o <临时目录> -v n`，确认日志无 `IL2026`/`IL3050` 警告且 exe 可启动。
- **所有页面级返回按钮统一放在标题栏**：不要在页面内容区（标题、筛选条上方等）另放返回按钮。返回按钮位于 `UI/Components/TitleBar.awaui` 的 `.tb-back` 槽位，由 `ShowBack` 按当前路由显示并调用 `Ctx.Route.Back()`；新建需要返回的页面时把路由名加入 `ShowBack` 条件即可（参考 `video`、`space`、`cinema`）。页内的二级视图（收藏夹内、合集内、弹窗步骤等）不算页面级返回，不受此限。
- **所有弹窗默认可拖动**（含以后新增的 `.modal-veil` 内 `.modal`）：按住弹窗的非交互区域可 1:1 拖动，按钮/输入框保持原行为，关闭再打开时回到居中。实现集中在 `UI/Components/Shell.awaui` 的全局 pointer 处理 + `UI/ModalDrag.cs`，新增弹窗沿用 `.modal-veil > .modal` 结构即可；含原生 WebView 的播放页 / 直播间（`video`、`live` 路由）除外。
