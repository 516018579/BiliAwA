# BiliAwA icon pass — before / after

## What changed

`UI/Icons.cs` still exposes the same 105 icon keys (`Icons.Get("...")`), so call sites are unchanged.

Removed the bespoke hand-drawn icon implementations (13 `Muse*` glyphs built with the private `Muse()` helper + 2 custom `RailView` / `RailDanmaku` icons = 15). Each legacy key now holds a verbatim original SVG source:

| Keys | New source |
| --- | --- |
| `MuseActivity` (动态) | Bilibili homepage rendered DOM — `.channel-icons` 动态 original SVG (stroke colors mapped to `currentColor` for theming) |
| `MuseFlame` (热门/热榜) | Bilibili homepage rendered DOM — `.channel-icons` 热门 original SVG (`#ffffff` → `currentColor`) |
| `MuseMail` (私信) | Bilibili homepage right-entry 消息 original SVG — `docs/icon-sources/message.svg` |
| `MuseHistory` (我的/历史) | Bilibili homepage right-entry 历史 original SVG — `docs/icon-sources/history.svg` |
| `MuseHome` | existing upstream Lucide `House` original string |
| `MuseLive` | existing upstream Lucide `Video` original string |
| `MuseMoon` / `MuseSun` | existing upstream Lucide `Moon` / `Sun` original strings |
| `MuseSliders` | existing upstream Lucide `Settings2` original string |
| `MuseSpark` | existing upstream Lucide `Sparkles` original string |
| `MuseAnime` | existing upstream Lucide `Tv` original string |
| `MuseCinema` | existing upstream Lucide `Clapperboard` original string |
| `MuseBento` | existing upstream Lucide `LayoutGrid` original string |
| `RailView` | existing upstream Lucide `PlaySquare` original string |
| `RailDanmaku` | existing upstream Lucide `Subtitles` original string |

The rest of the dictionary was already verbatim upstream Lucide paths (plus previously extracted official `BiliLike` / `BiliCoin` / `BiliFav` silhouettes and a few illustrated/player glyphs), and is untouched.

## Important scope note

This does **not** mean every control in the app has a Bilibili-brand original. Only the four glyphs above have direct public Bilibili originals. Generic controls (volume, Wi-Fi, arrows, sliders, etc.) use the original Lucide upstream paths already shipped in the dictionary; they were not redrawn. Embedded `Player/` web UI, custom illustrated `LuckyBagFill` / `MysteryCard`, native Windows caption glyphs, and app artwork are outside this icon pass.

## Files

- `before-home.png`, `after-home.png` — same default home page, 1984×1360 native captures (feed content naturally differs; icons are the comparison target).
- `before-dynamic-search.png` — original user-state capture before changes (动态 page + search overlay).
- `compare-before-after-full.png` — full-window side-by-side board.
- `compare-icons-detail.png` — left rail 1:1 + top tabs 1.5× detail board.

Build verification: full rebuild compiles the icon dictionary with 0 errors; `Icons.cs` produces no compiler warnings. Existing unrelated AwAUI markup / nullable warnings elsewhere in the project are unchanged in kind.
