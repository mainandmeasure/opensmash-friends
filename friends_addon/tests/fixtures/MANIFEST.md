# Download discovery fixtures

Captured on 2026-12-28 Eastern time from the public WordPress REST API. Each directory contains the two response envelopes and the exact UTF-8 `content.rendered` body for each post, named by slug. Treat HTML files as parser input. Existing snapshots should be reused on subsequent runs.

Both APIs returned HTTP 200 through ordinary HTTP. Each source contributed 200 distinct posts in descending publication order. Both requests used `per_page=100`, `page=1` or `page=2`, and `_fields=id,slug,link,content`. FitGirl used category 5. DODI has no category 5, so its sample uses the unfiltered posts collection.

| Response | SHA-256 |
|---|---|
| [DODI page 1](sources/dodi/page-1.json) | `0408c78cfd607e51e6acd4ab3e95a2bff7042d197fe84d154e09de2ab8947e24` |
| [DODI page 2](sources/dodi/page-2.json) | `0f2639fd5792e11736ca59a962998efb350036b16ecf51163d241f585c7feb96` |
| [FitGirl page 1](sources/fitgirl/page-1.json) | `545faab42858ef3e5bb696b818a4a23e834eb32ead770ad892f9ba7823a5d353` |
| [FitGirl page 2](sources/fitgirl/page-2.json) | `ebdffabbf6f4a8cea9d3e21c640a1f31d6c798f73f7e24318ff67297fe6e9bf9` |

## Discovery audit

The count uses unique HTTP(S) anchor URLs per post on the file hosts and download gateways observed in the corpus. It excludes torrent links, discussion and screenshot links, ordinary source-page links, and the Zovo mod link. Paste entries count only when labeled as filehoster links. The launcher build's current URL predicates supplied the three routing counts. This measures admission to the current pipeline. Live host resolution and archive integrity require separate verification.

| Hostname | URLs | Share | Archive candidate | Provider lookup | Falls through |
|---|---:|---:|---:|---:|---:|
| filekeeper.net | 1,475 | 24.93% | 1,387 | 88 | 0 |
| fuckingfast.co | 1,472 | 24.88% | 0 | 1,472 | 0 |
| datanodes.to | 1,459 | 24.66% | 1,372 | 87 | 0 |
| zovo.to | 1,001 | 16.92% | 0 | 0 | 1,001 |
| paste.fitgirl-repacks.site | 444 | 7.51% | 0 | 0 | 444 |
| filecrypt.cc | 34 | 0.57% | 0 | 0 | 34 |
| www.keeplinks.org | 28 | 0.47% | 0 | 28 | 0 |
| www.swiftuploads.com | 3 | 0.05% | 0 | 0 | 3 |
| Total | 5,916 | 100% | 2,759 | 1,675 | 1,482 |

The highest-frequency unhandled hosts are Zovo, FitGirl Paste, and FileCrypt. The source corpus establishes the first-hop links only. Landing and final-step responses are still required before authoring any resolver profiles.

326 posts have multiple eligible URLs under one host. The existing `ArchivePart.Group` finds numbered sets in 133 posts among archive candidates visible in the snapshots. Five examples follow.

| Post | Host | Observed structure |
|---|---|---|
| `reanimal` | datanodes.to | Six filename-numbered volumes in one set |
| `the-grinch-2-saving-christmas` | datanodes.to | Two filename-numbered volumes in one set |
| `hell-is-us` | datanodes.to | Nine filename-numbered volumes in one set |
| `s-t-a-l-k-e-r-2-heart-of-chornobyl` | zovo.to | Seven opaque links. Archive basenames and file structure are unavailable. |
| `crimson-desert` | zovo.to | Nine opaque links. Archive basenames and file structure are unavailable. |

Literal `magnet:` appears in 200 of 200 FitGirl bodies and zero of 200 DODI bodies, for 50% of the corpus. External links can expose additional transport choices outside this snapshot.

The current UI allows seven seconds for a background WebView2 probe and 25 seconds for the shared source-resolution attempt. These are implementation inputs for the later interactive budget change. The public snapshot requests ran independently of those UI deadlines.


## Landing-page checks

One first-hop URL per unhandled host was checked with redirects disabled. Zovo returned HTTP 200 HTML with no form in that landing response. FitGirl Paste returned HTTP 200 HTML. FileCrypt returned HTTP 403 with a Cloudflare challenge. These checks establish reachability only. They yielded no validated final-step response or CDN URL. The checkout's pre-commit foundation check still requires a prepared OpenSmash game fixture.
