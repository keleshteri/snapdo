# SnapDo website

A one-page static site: no build step, no framework, no tracking, and nothing loaded from other sites. Open `index.html` in a browser to preview it.

| File | What it is |
|---|---|
| `index.html` | The page |
| `style.css` | Its styles, light and dark |
| `demo.js` | The mini SnapDo at the top (runs in the browser only) |
| `img/` | `icon.png` and `share.png` are copies of the extension's icon and store screenshot; `app.png` is the app window cropped from that screenshot |

The download button opens the latest GitHub release, so the page doesn't change with each version.

The site is at <https://keleshteri.github.io/snapdo/>. A change here goes live when it reaches `main` (`.github/workflows/website.yml`).
