#!/usr/bin/env python3
"""Rewrite BiliGo's web CSS for the AwAUI CSS subset.

AwAUI supports a DOM-like subset: div/span/text/img/input/textarea. HTML tag
selectors for elements that do not exist there are rewritten to classes that
the ported markup carries (btn-el, t-p, t-h2, ...). color-mix()/backdrop-filter
and other unsupported features are precomputed or dropped.
"""
import re, sys

SRC = '/Users/kuro/Project/BiliGo/src/styles/app.css'
DST = '/Users/kuro/Project/BiliAwA/Styles/app.css'

ACCENTS = {
    'pink': '#fb7299', 'snow': '#e8ebf2', 'blue': '#7aa2ff', 'mint': '#4fd1a5',
    'orange': '#ff9f45', 'violet': '#a78bfa', 'cherry': '#ff5f7e', 'lime': '#b6e64a',
    'bili': '#00aeec',
}
TAGS = {
    'button': 'btn-el', 'b': 't-b', 'i': 't-i', 'strong': 't-strong', 'em': 't-em',
    'small': 't-small', 'p': 't-p', 'h1': 't-h1', 'h2': 't-h2', 'h3': 't-h3',
    'h4': 't-h4', 'h5': 't-h5', 'h6': 't-h6', 'section': 't-section',
    'header': 't-header', 'footer': 't-footer', 'ul': 't-ul', 'ol': 't-ol',
    'li': 't-li', 'a': 't-a', 'select': 't-select', 'label': 't-label',
    'code': 't-code', 'pre': 't-pre', 'table': 't-table', 'hr': 't-hr',
    'article': 't-article', 'nav': 't-nav', 'main': 't-main', 'dl': 't-dl',
    'dt': 't-dt', 'dd': 't-dd',
}

def rgb(h):
    h = h.lstrip('#')
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))

def rgba(c, a):
    return f'rgba({c[0]}, {c[1]}, {c[2]}, {a:g})'

def blend(a, b, p):
    ar, ag, ab = rgb(a); br, bg, bb = rgb(b)
    return (round(ar * p + br * (1 - p)), round(ag * p + bg * (1 - p)), round(ab * p + bb * (1 - p)))

def main():
    css = open(SRC, encoding='utf-8').read()

    pcts = sorted({int(m.group(1)) for m in re.finditer(r'color-mix\(in [a-z]+, var\(--accent\) (\d+)%', css)})

    def accent_block(name):
        c = rgb(ACCENTS[name])
        out = [f'.accent-{name} {{',
               f'  --accent: {ACCENTS[name]};',
               f'  --accent-ink: #ffffff;']
        for p in pcts:
            out.append(f'  --accent-a{p}: {rgba(c, p / 100)};')
        for p in (72, 60):
            out.append(f'  --accent-w{p}: {rgba(blend(ACCENTS[name], "#ff9db8", p / 100), 1)};')
        for p in (72, 60):
            out.append(f'  --accent-w2{p}: {rgba(blend(ACCENTS[name], "#ff8fb2", p / 100), 1)};')
        out.append('}')
        return '\n'.join(out)

    # 1. precompute color-mix()
    def mix(m):
        pct = int(m.group(1)); tail = m.group(2)
        if 'transparent' in tail:
            return f'var(--accent-a{pct})'
        if '#ff9db8' in tail:
            return f'var(--accent-w{pct})'
        if '#ff8fb2' in tail:
            return f'var(--accent-w2{pct})'
        return 'rgba(255, 255, 255, 0.12)'
    css = re.sub(r'color-mix\(in [a-z-]+, var\(--accent\) (\d+)%,([^)]*)\)', mix, css)
    css = re.sub(r'color-mix\(in srgb, var\(--panel-2\) 70%, transparent\)', 'rgba(255,255,255,0.05)', css)
    css = re.sub(r'color-mix\(in srgb, var\(--line\) 78%, transparent\)', 'rgba(255,255,255,0.07)', css)
    css = re.sub(r'color-mix\(in srgb, var\(--line\) 60%, transparent\)', 'rgba(255,255,255,0.05)', css)
    css = re.sub(r'color-mix\(in srgb, var\(--panel-solid\) 88%, transparent\)', 'rgba(255,255,255,0.06)', css)
    css = re.sub(r'color-mix\([^()]*\)', 'rgba(255,255,255,0.10)', css)

    # 2. theme + shell base
    css = css.replace('[data-theme="light"]', '.theme-light')
    css = re.sub(r'^html,\s*body,\s*#root\s*\{', r'html, body, #root, .shell {', css, flags=re.M)
    css = re.sub(r'^:root\s*\{', r':root, .shell {', css, flags=re.M)
    css = re.sub(r'inset:\s*0;', 'top: 0; right: 0; bottom: 0; left: 0;', css)
    css = re.sub(r'place-items:\s*([^;]+);', r'align-items: \1; justify-content: \1;', css)
    css = re.sub(r'-?(?:webkit-)?backdrop-filter:[^;]+;', '', css)

    # 3. unsupported tag selectors -> classes carried by the markup
    def tag_sub(m, tag):
        return m.group(1) + '.' + TAGS[tag]
    for tag in sorted(TAGS, key=len, reverse=True):
        css = re.sub(r'(^|[\s,>+~(])(?:' + tag + r')(?=[\s,.:#\[\]>+~)]|$)',
                     lambda m, t=tag: tag_sub(m, t), css, flags=re.M)

    css = css.replace('.t-svg, svg', '.tx-svg')
    css += '\n\n/* accent palettes */\n' + '\n'.join(accent_block(n) for n in ACCENTS) + '\n'
    open(DST, 'w', encoding='utf-8').write(css)
    print('wrote', DST, len(css))

if __name__ == '__main__':
    main()
