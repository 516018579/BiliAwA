# AwAUI UI port guide (BiliGo → BiliAwA)

Port the BiliGo React UI (source of truth: `/Users/kuro/Project/BiliGo/src`, CSS: `/Users/kuro/Project/BiliGo/src/styles/app.css`) to AwAUI markup in `/Users/kuro/Project/BiliAwA`. Visual parity matters: reuse the same class names, text, and structure. The existing global stylesheet `Styles/app.css` is generated from the Go app.css and already contains every class.

## Ground rules learned the hard way

- Intrinsic markup elements are ONLY: `div`, `span`, `text`, `img`, `input` (plus `svg` via the `<Icon>` element). `aside, header, footer, section, label, i, b, strong, p, h1..h6, ul, ol, li, a, button, table` do NOT exist and fail the build with `AW4002`. Replace:
  - `button` → `<AwAUI.UI.Button class="btn-el …">`
  - `p` → `<text class="t-p">`, headings → `<text class="t-h1">` … `t-h6`, `b/strong` → `<text class="t-b">`, `i` → `<span>`
  - `section/header` → `<div class="t-section">` / `<div class="t-header">`, `ul/ol/li` → `<div class="t-ul">`, `a` → `<span class="t-a">`
- **Every** `AwAUI.UI.Button` and every element styled like a button needs `class="btn-el …"`, because the CSS `button{…}` reset was retargeted to `.btn-el`. Primary buttons: `class="btn-el btn primary small"`. Icon-only: `class="btn-el icon-btn"`.
- Event handlers on `AwAUI.UI.Button` are `Action<PointerEvent>`; bind no-arg methods with a lambda: `@onclick="@(() => DoIt())"`, async: `@onclick="@(() => _ = LoadAsync())"`. On plain elements `@onclick="@(() => …)"` works the same (PointerEvent arg optional).
- `@oninput`, `@onchange` receive `InputEvent`; `value="@state.Value"`; text events like `@onkeydown` receive `KeyEvent` (`e.Key == "Enter"`).
- Attribute values must be quoted: `class="@(x ? "a" : "b")"`; C# expressions start with `@`. Do not put unquoted text in an attribute.
- `<Icon Document="@Icons.Get("Play")" Size="16px" />` is the icon element. Only these 69 icons exist: AppWindow ArrowLeft Check ChevronDown ChevronLeft ChevronsRight Clapperboard Clock Clock3 Compass ExternalLink Eye Fan Filter Flame Gauge Heart History House Info LayoutGrid Loader2 LogIn Mail MapPin Maximize MessageCircle MessageCircleMore MessageSquare Minimize Moon MoreVertical Palette PanelRightClose PanelRightOpen Pause Play PlayCircle PlaySquare Radio RefreshCw Repeat2 RotateCcw RotateCw Search Send Settings Settings2 Shapes Share2 Smartphone Sparkles Star Subtitles Sun ThumbsDown Trash2 Trophy Tv UserRound UserX Users Video Volume1 Volume2 VolumeX WifiOff X Zap. Never edit `UI/Icons.cs` (shared); if a truly missing icon is unavoidable, use the closest one above.
- `style="..."` is a string; `style="@($"width:{w}px")"` works. `hidden`, `disabled`, `title`, `alt`, `loading` are plain attributes.
- Dynamic lists: `@foreach (var x in _items.Value) { … }`; conditionals with `@if`.
- `--i` style variables from the Go UI are unnecessary; drop index animation vars (`style={{["--i"]: i}}`).

## Component pattern

```razor
<div class="page dyn-page">
  @foreach (var item in _items.Value) { <div class="…">@item.Text</div> }
</div>

@code {
    private readonly State<List<DynamicItem>> _items = new(new List<DynamicItem>());
    private readonly State<bool> _loading = new(true);
    private readonly State<string> _error = new("");
    private CancellationTokenSource? _cts;

    protected override void OnMount()
    {
        base.OnMount();
        _cts = new CancellationTokenSource();
        Router.Changed += OnRoute;         // optional: react to route changes
        _ = LoadAsync();
    }

    protected override void OnUnmount()
    {
        Router.Changed -= OnRoute;
        _cts?.Cancel();
        base.OnUnmount();
    }
}
```
`readonly State<T>` fields are reactive: reading `.Value` in the markup subscribes the component; assigning `.Value` (any thread, including async continuations) re-renders it. Do not mutate the object inside a State and expect a render — always assign a new list/object.
There is no `useEffect`; load in `OnMount`, and reload on prop/key/route change via `Router.Changed` or by comparing a stored key inside an event handler. Route data: `Router.Current.Value` (`Name`, `Part(i)`, `Get("q")`, `Int("p")`, `Long("id")`, `Hash`). Navigation: `Router.Navigate("/video/BV1xx?p=1")`, `Router.Back()`, `Router.Replace(...)`.
Global state: `AppState.Settings.Value` (SettingsModel), `AppState.Auth.Value` (AuthStatus), `AppState.LoginOpen.Value`, `AppState.Toast("…")`, `AppState.UpdateSettingsAsync(new { player = new { volume = 50 } })`, `AppState.Settings` changed event: `AppState.SettingsChanged += handler`.

## Data access

`BiliAwA.Core.AppServices.Bili` (type `BiliService`) is the only data source; `AppServices.Settings`/`Media` too. Methods are named without an `Async` suffix (e.g. `Bili.Popular(page, ct)`, `Bili.Detail(bvid, ct)`, `Bili.Comments(aid, page, ct)`), see `/Users/kuro/Project/BiliAwA/Core/BiliService.cs` for the full list and `/Users/kuro/Project/BiliAwA/Core/Models.cs` for the DTOs. Images: `Fmt.Img(url, width)`, `Fmt.Face(url)`; counts/time: `Fmt.Count`, `Fmt.ShortCount`, `Fmt.Duration`, `Fmt.Ago`, `Fmt.DateTime`, `Fmt.Date`, `Fmt.Timecode`.
Use `<VideoTile Card="@v" />` for video cards and `<VideoTile Card="@v" Kind="live" />` for live cards (already implemented).

## Build & isolation (IMPORTANT — several agents build concurrently)

Because several agents build the same project concurrently, **build a private copy** (the `BaseIntermediateOutputPath` property leaks into the referenced Core project and corrupts it, so do not use that trick):

```bash
rm -rf /Users/kuro/Project/.<yourname>-test && rsync -a --delete --exclude obj --exclude bin --exclude .git /Users/kuro/Project/BiliAwA/ /Users/kuro/Project/.<yourname>-test/ && cd /Users/kuro/Project/.<yourname>-test && ~/.dotnet/dotnet build 2>&1 | tail -30
```

Always sync before building (your edits live in the real checkout; the copy is throwaway). Never run a bare `dotnet build` inside `/Users/kuro/Project/BiliAwA` and never launch the app.

## Files you must NOT modify

`BiliAwA.csproj`, `UI/Icons.cs`, `UI/AppState.cs`, `UI/Route.cs`, `UI/Format.cs`, `UI/GlobalUsings.cs`, `UI/Components/{Shell,TitleBar,Sidebar,VideoTile,MessagePopup,LoginModal,Tabs}.awaui`, `UI/Pages/Home.awaui`, `Styles/app.css`, `Core/**`, `Player/**`. Add page CSS only to your assigned `Styles/pages-*.css`. Only create/edit the files assigned to you.

## Framework traps (found while finishing the port)

1. **Component instances are re-created, not reused.** When a parent rebuilds, every child
   component gets a brand-new instance; the tree keeps the first mounted one. Any state a
   child assigns to itself after mount (props, caches) never reaches the live element.
   Fix: put cross-render state in a `static` field (or in `AppState`), as `PlayerHost` does
   with `s_pendingLoad` and `TitleBar` with its search `State<string>`.
2. **Only a few hundred `@`-attributes are wired for intrinsic elements.** `@onclick`,
   `@oninput`, `@onkeydown`, `@onfocus` and `@bind` all work on `<input>`; a native text
   field only raises `input` after the IME composition commits, so a raw key press sequence
   can look like "state never updates" in tests.
3. **The Mac CSS engine drops compound and descendant selectors** (`.a.b`, `.a .b`) even
   though `awaui.css` compiles them. Style per single class, and use a distinct class per
   part (`rtTitle`, `rtThumb`, …) instead of nesting. Last stylesheet wins only when the
   selector actually matches, so check `Styles/compat.css` before assuming a rule applied.
4. **`display:grid`, `aspect-ratio`, `clamp()`, `line-clamp` and `padding` shorthand are
   unreliable.** Prefer explicit `width`/`height` on every part, and absolute placement for
   any text block whose height must not depend on content.
5. **Layout constants live in CSS, text lives in the markup.** Because measurement of a text
   node uses its own line height, a title box taller than its content will paint the text
   over whatever sits beside it; give the box a fixed height and `overflow:hidden`.

## UI motion convention (always apply)

- **Every expand/collapse interaction must animate** (comment long text, pinned comments,
  descriptions, collections, settings sections and any future expandable UI). Do not toggle
  instantly and do not wait for the user to ask.
- Reuse the project's existing recipe: keep the content mounted inside an `overflow:hidden`
  clip, animate the clip height from `Root.Clock.Schedule` with `SetStyleOverride("height", ...)`
  (about 220–280 ms, ease-out cubic, ~15 ms per frame). Do not drive frames through `State`
  or rebuild content. Respect `AppState.Settings.Value.Motion` and jump directly when disabled.
- Reference implementations: `UI/Components/VideoDescription.awaui` and the pinned-comment
  `AnimatePin` in `UI/Components/CommentList.awaui`.
