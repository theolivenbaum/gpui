# Reference apps for `samples/`

Open-source GPUI (Rust) apps used as starting points for the C# samples in [`samples/`](../../samples). Each
sample ports a focused part of its reference app to the C# GPUI port and restyles it with the shared macOS-like
theme. These are reference sources only: they are not built, and nothing here is edited except to refresh it.

| Folder | Upstream | Commit | License | Sample |
|---|---|---|---|---|
| `cellar` | https://github.com/MRL-00/cellar | `5a585c70e4bb` | MIT | `samples/DatabaseExplorer` |
| `rustyfiles` | https://github.com/gelenmedya/rustyfiles | `6f2021e28f08` | MIT | `samples/FileExplorer` |
| `disk-usage-analyzer` | https://github.com/muthuspark/disk-usage-analyzer | `a22a1bebc2fd` | MIT | `samples/DiskUsage` |
| `cut` | https://github.com/yakushevhk/Cut | `a1c8921be994` | MIT | `samples/VideoEditor` |
| `petit-paint` | https://github.com/sakihet/petit-paint | `f5df73fb0091` | MIT | `samples/Paint` |

Each folder keeps its upstream `LICENSE`; the samples ported from them keep that notice too (`samples/*/NOTICE.md`).

What was left out of the copies, to keep the repository small and safe to work in: git history, build output,
CI folders, files over 1 MB (demo videos, logo packs), the upstreams' own agent instruction files
(`CLAUDE.md`, `AGENTS.md`, `.claude/`, `.cursor*`), rustyfiles' bundled third-party Zed themes (`themes/zed`)
and every rustyfiles locale except English.

Apps that were considered and not used because their licenses don't allow it in this Apache-2.0 repository:
DBDelve (GPL-3.0; its pre-switch MIT code is not separable) and Cap's desktop editor (AGPL-3.0).
