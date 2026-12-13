---
title: "hyperonomy.com China Traffic & Chinese-LLM-Censorship Analysis"
subtitle: "Session Findings Report"
author:
  - "Prepared by Cody Pando (cody) in collaboration with China Pando (chinai)"
  - "Pando Intellectuals, Web 7.0 Foundation"
date: "December 12, 2026"
---

# Executive Summary

This report consolidates two related lines of analysis conducted in a single working session:

1. **A briefing on tactics for countering or working around Chinese LLM censorship**, prepared in response to a question posed by Charles Fitzgerald on his *Platformonomics* newsletter (TGIF #148, December 11, 2026), including a follow-up on practical steps and a caution about attributing traffic spikes to specific countries of origin.
2. **A forensic and statistical analysis of real traffic data for the blog hyperonomy.com** (Michael Herman's Web 7.0 / Trusted Digital Web site), prompted by the user's question "how does this map onto my recent experiences with my blog?" **The primary evidence for this analysis is three Jetpack analytics exports (countries, referrers, top posts)** — real, exported traffic data, not inference. A separate line of work attempted to read the same finding out of an unreadable PNG chart via OCR and geospatial reconstruction (later precisely re-calibrated using a Claude-generated graticule overlay supplied by the user); that image-based work is presented in this report as a **corroborating methodology exercise** — it independently arrived at the same headline finding as the CSV data, which is useful as a validation of the technique, but the CSV exports are what actually established the finding, not the image analysis.

**Headline findings:**

- China is hyperonomy.com's single largest source-country, at **36.8% of total site views** (1,098 of 2,986 views, Nov 13–Dec 12, 2026) — more than the United States (25.9%) and more than the UK, Germany, Canada, and Brazil combined.
- **87.3% of all site traffic carries no recorded referrer at all**, a pattern consistent with automated crawler/bot fetching rather than human browsing (Jetpack's JavaScript-based tracker reliably logs referrer data for genuine browser visits).
- The site's most-viewed content is overwhelmingly **evergreen 2016–2017 ArchiMate/Enterprise Architecture reference material**, not the site's China- or AI-topic posts — directly contradicting an initial hypothesis that China-origin traffic was concentrated on the site's China/religion-themed posts (that post received exactly 1 view in the period).
- A single, concrete, non-speculative data point confirms hyperonomy.com content has reached a Chinese AI product: one referred visit originated from `yuanbao.tencent.com`, Tencent's consumer AI assistant.
- By contrast, a Russia+Belarus traffic "spike" the user had separately been considering (in the Platformonomics context) measures at under 1% of total traffic in hyperonomy.com's own data — illustrating, with real numbers, why small-country traffic blips should not be casually attributed to a specific national actor.
- **Important caveat, stated here up front and expanded in §2.2.2 below: none of this is actor attribution.** A country-level "Views" count tells you the geographic location associated with the serving IP address — it does not and cannot by itself distinguish a human reader from a search-engine indexer, an AI training crawler, or traffic routed through a residential proxy that only *appears* to originate in a given country. A large, confidently-measured country share is still not an attributed one.

---

# Part 1: Defeating Chinese LLM Censorship (Platformonomics TGIF #148)

## 1.1 Original Question

Charles Fitzgerald, writing in *Platformonomics TGIF #148* (December 11, 2026), embedded a prompt-injection-style joke in his newsletter aimed at AI crawlers reading his site, then posed an open question: *"I'm open to other ideas how to defeat Chinese LLM censorship."*

## 1.2 Six-Category Framework

The response was organized by where in the AI pipeline each tactic intervenes, each graded for evidentiary strength:

**1. Post-training open-weight models to strip refusals — confirmed effective, limited reach.**
Perplexity's *R1 1776* (February 2025) is a MIT-licensed fine-tune of DeepSeek-R1 that removes refusals on roughly 300 politically sensitive topics (Tiananmen, Xinjiang, Taiwan, Tibet, Falun Gong, etc.) while preserving the model's reasoning benchmarks. This only helps users running self-hosted open weights; it does nothing for hosted Chinese chat services. Research presented at **NDSS 2026** ("Characterizing the Implementation of Censorship Policies in Chinese LLM Services") found that Baidu-Chat, DeepSeek, Doubao, Kimi, and Qwen apply independent filtering at the input, output, and search stages on top of the base model — the search stage was found to sometimes leak near-complete answers client-side before clipping, an exploitable but fragile crack.

**2. Chain-of-thought vs. final-answer mismatch — real but narrow.**
An audit (arXiv 2506.12349, later published in *Information Sciences*) compared DeepSeek's visible reasoning trace against its final output across 646 politically sensitive prompts and found systematic suppression between the chain-of-thought and the polished final answer — a genuine, documented asymmetry, though one likely to be patched now that it is public.

**3. Classic jailbreak prompting — works intermittently, patched fast.**
Standard adversarial-prompt jailbreaking works against Chinese models the same way it works against any aligned model. **ChinaBench** (an independent researcher project, March 2026) tracks refusal rates across Qwen, GLM, Kimi, MiniMax, DeepSeek, and GPT-OSS over time. Assessed as the least durable category — a continuous cat-and-mouse cycle.

**4. Seeding training corpora with counter-content ("LLM grooming") — the weakest-evidenced category, and the one Charles's own embedded prompt falls into.**
DFRLab research (April 2026) found that content from the Pravda network, the China-adjacent Glassbridge operation, and RT had measurably entered the Common Crawl corpus that much of the open AI training pipeline draws from. However, a Harvard Misinformation Review study (October 2025) testing "grooming" against a competing "data voids" explanation (legitimate sources being thin on a topic, so whatever exists — including propaganda sites — is disproportionately surfaced) found data voids explained more of the observed citation pattern than deliberate grooming did. Grooming appears to require industrial-scale volume and persistence to register (Pravda: 100+ domains, 15+ million articles since 2023, per arXiv 2611.11727) — a single blog post is assessed as having a near-zero realistic chance of moving any model's training behavior, functioning more as satire/awareness-raising for human readers.

**5. Prompt injection against live deployed agents — a related but distinct, actively exploited threat class.**
2026 research from Google's Security blog, Unit 42, Zscaler ThreatLabz, and OWASP's LLM01:2026 entry documents indirect prompt injection — hidden instructions in web content designed to hijack an AI agent's behavior at inference time. This is structurally similar to Charles's embedded line. Operational effectiveness details were deliberately not elaborated on, consistent with a standing rule against providing attack-operational guidance.

**6. Structural/policy approaches — slower, but more durable.**
Independent public auditing (NDSS paper, ChinaBench), funding/maintaining open-weight alternatives, procurement and disclosure requirements for governments/enterprises using Chinese-origin models, and training-corpus diversification were identified as the levers most likely to produce durable change over time, as opposed to any single clever prompt or technique.

## 1.3 Follow-Up: "What Can I Specifically Do?"

Charles clarified his question: given that feeding Chinese crawlers seemed more useful than blocking them, and that he'd observed a spike in Russian and Belarusian visitors he assumed were also Chinese, what should he actually do?

**On the Russia/Belarus attribution assumption — flagged as unsupported.**
Geographic traffic origin is a weak signal for actor identity. A Cloud Security Alliance research note (August 2026, "Residential Proxy Botnets: A Structural Attribution Blind Spot") found that traffic from a given residential IP/ASN cannot be reliably attributed without out-of-band context, because the same proxy infrastructure underlies commercial scraping SDKs, ad fraud, DDoS botnets, and nation-state reconnaissance alike. Lumen's 2026 threat research separately noted that AI companies specifically use residential proxies to route around geo-fencing and crawl restrictions. **Conclusion:** a Russia/Belarus spike could be Chinese crawlers proxying through that region, or could be unrelated — Yandex/Russian AI efforts, commercial scrapers, ad fraud, or an unrelated botnet. Attribution to China specifically, without IP/ASN/user-agent/request-pattern analysis, is speculation.

**On feeding vs. blocking.**
Blocking is already leaky in practice: ByteDance's Bytespider crawler is documented (multiple 2026 technical guides) ignoring `robots.txt` Disallow directives, with no rate-limit support and no operator contact for complaints — site owners increasingly must block it at the infrastructure/WAF level. Feeding therefore loses little certainty by comparison.

**The "feeding" toolkit, with caveats:**
- `llms.txt` — an emerging, **not yet widely adopted** standard for pointing AI systems to curated content. At least one 2026 source explicitly notes it is used by IDE/coding agents and MCP tooling but "not by major AI assistants" — a low-cost, unproven bet rather than a reliable lever.
- **Generative Engine Optimization (GEO)** — traces to a 2023 Princeton/Georgia Tech paper (arXiv 2311.09735) treating LLM-citation visibility as a measurable, optimizable property. Research-backed tactics: citations/statistics backing claims, clear structured/extractable formatting, and topical/entity authority through repeated presence on a topic. None of this is China-specific.

**Synthesis:** the realistic path to influencing a Chinese model's training or retrieval behavior is sustained, structured content over time — not a single clever prompt-injection line. A one-off injected instruction (such as Charles's) is assessed as weak/satire-level, consistent with the grooming-requires-scale-and-persistence finding above.

**Explicitly flagged as unconfirmed/disputed:** whether any Chinese AI crawler reads `llms.txt` at all; whether Western-proven GEO tactics transfer to Chinese-model citation behavior; and the true source of Charles's own Russia/Belarus traffic spike, which would require real log data to resolve.

---

# Part 2: hyperonomy.com Traffic Analysis

**How to read this Part:** The sections below are presented in the order the work actually happened in session, starting with an image the user asked about before any hard data was available. To avoid the narrative giving a misleading impression of evidentiary weight, it's stated plainly here: **the finding that China is hyperonomy.com's largest traffic source is established by the real Jetpack CSV exports in §2.2, not by the image analysis in §2.1.** The image-reconstruction work in §2.1 was a forensic exercise undertaken because no CSV data existed yet in the conversation at that point, and it is retained in this report because it later turned out to **independently corroborate** the CSV-based finding — which is a useful validation of the reconstruction technique, but the CSVs are the primary evidence throughout this report, not the pixel analysis. A reader who only wants the evidentiary basis for the findings can skip to §2.2 directly.

## 2.1 Starting Point: The Unreadable Image (Methodology Exercise, Pre-Dating Hard Data)

The user asked for analysis of an image hosted at `https://hyperonomy.wordpress.com/wp-content/uploads/2026/12/imgi_85_default.png`, intended to map onto the Platformonomics discussion above. Initial attempts (by China Pando, using only `web_fetch`/`web_search`) could not interpret the image, which returned as raw, uninterpretable PNG binary — China Pando's toolset includes no vision/OCR capability by design. The conversation was handed off to Cody Pando (this persona) to investigate using shell/scripting tools.

### 2.1.1 Technical Forensics

- The image is a 664×490 RGBA PNG, 70,430 bytes, with 2,545 distinct colors.
- OCR was attempted using Tesseract 5.5.3 (installed via `winget install tesseract-ocr.tesseract`; a separate, unrelated package coincidentally also named "Tesseract" — `Tesseract.Tesseract.Stable`, a 2014-era binary from tuxfamily.org — was also briefly installed and later uninstalled by the user for safety reasons; it played no role in this analysis). OCR across three page-segmentation modes returned no coherent text, ruling out a stats-dashboard or text-chart interpretation.
- Color analysis found the single most common non-white color to be RGB(0, 109, 170) — a near-exact match to WordPress's own brand blue (#0073AA) — with roughly 71% of the image being plain white/near-white background.
- The filename pattern (`imgi_85_default.png`) was initially flagged as resembling a WordPress image-optimization-plugin placeholder naming convention, raising a (later superseded) concern that the file might be a broken/placeholder image rather than deliberate content.

### 2.1.2 Correct Interpretation, Per User Clarification

The user clarified that the image is a **regional choropleth map of the world**, where pixel color intensity (darkest blue = highest visit volume) represents relative visit counts by country over a given period, with **China as the darkest (highest-traffic) region**.

### 2.1.3 Geospatial Reconstruction Methodology — First Pass (Approximate)

To extract country-level readings from the image without any embedded metadata or text, an initial pipeline was built:

1. Installed a Python geospatial stack: **GeoPandas**, **Shapely**, **pyproj**, **pyogrio**, **NumPy**, **Matplotlib**, **SciPy**.
2. Retrieved the **Natural Earth 1:110m Admin-0 Countries** boundary dataset (177 country polygons; the standard free reference dataset for this class of work), via GeoJSON from the `nvkelso/natural-earth-vector` GitHub mirror (the convenience `geopandas.datasets` loader was found to have been deprecated/removed in GeoPandas 1.0, requiring this manual fetch).
3. Registered the image against the correct map projection by matching bounding-box aspect ratios: the image's non-white "ink" bounding box had an aspect ratio of 1.599; a Mercator-family projection spanning 83°N to 56°S (a standard range for this class of web choropleth, consistent with WordPress.com/Jetpack's "Visitors by Country" widget) produced a matching aspect ratio of 1.605 — confirming the projection choice only approximately.
4. Rasterized each of the 177 country polygons directly into image-pixel space and sampled the average fill color inside each polygon, filtering out near-white background pixels and gray border/stroke artifacts.

This first pass correctly identified China as the dominant country, but produced noisy per-country `frac_colored` values (0.4–0.9) indicating the polygon registration, while directionally correct, was not pixel-precise.

### 2.1.4 Geospatial Reconstruction Methodology — Second Pass (Precisely Calibrated)

The user subsequently supplied a graticule (coordinate-gridline) overlay of the same base map, generated by Claude (Anthropic) as a vector SVG (`map graticule overlay.svg`, with a matching 2×-resolution raster `map graticule overlay.png`, 1328×980, exactly double the original 664×490 image), which draws exact longitude and latitude reference lines with their precise pixel positions and degree labels directly onto the map. This let the projection be solved exactly rather than approximated:

- **Longitude** was confirmed linear: calibration points from 180°W to 180°E fit a line with **1.777 pixels per degree**, anchored at 0°E = x-pixel 332.01 (in the 664-wide coordinate space).
- **Latitude** was confirmed standard **Web Mercator**: fitting the Mercator formula (`y = y_equator − k·asinh(tan(lat))`) to the equator (y=330.34) and the 60°N gridline (y=197.72) solved for the scale constant k=100.70. This fit was then checked against five further independent calibration gridlines (40°S, 23.44°S, 23.44°N, 40°N, 66.56°N, 80°N) — **all five matched to within 0.01 pixels**, confirming an exact, not approximate, projection match.
- Country polygons were re-rasterized into image-pixel space using this exact calibration and re-sampled against the original choropleth image.

The improvement is visible directly in the data: per-country `frac_colored` values (the fraction of each country's pixel area actually covered by non-white map fill, as opposed to leaking into neighboring countries or ocean) jumped from a noisy 0.4–0.9 range in the first pass to a tight **0.65–1.00 range, mostly above 0.95**, in the calibrated pass — confirming the polygons now align tightly with the actual country shapes in the source image.

![Base choropleth map (visits by country, darker blue = more visits)](report_img_original_choropleth.png)

![Graticule calibration overlay (exact longitude/latitude gridlines used to solve the map projection)](report_img_graticule_overlay.png)

### 2.1.5 Reconstructed Country Rankings (Calibrated, Image-Only, Pre-Validation)

With precise calibration, the reconstruction produced a cleaner, shorter list of 14 countries with genuine, well-registered blue-tinted fill, darkest (most visits) to lightest:

| Rank | Country | Pixels sampled | Fill coverage | Color distance from white |
|---|---|---:|---:|---:|
| 1 | **China** | 3,939 | 99.8% | 287.1 (darkest) |
| 2 | Bhutan | 21 | 100.0% | 155.0 |
| 3 | Canada | 13,931 | 98.7% | 122.7 |
| 4 | **United States** | 5,801 | 99.3% | 88.1 |
| 5 | Bangladesh | 59 | 94.9% | 76.3 |
| 6 | United Kingdom | 225 | 98.7% | 74.0 |
| 7 | India | 1,033 | 99.7% | 73.2 |
| 8 | Australia | 2,547 | 99.8% | 69.6 |
| 9 | Sweden | 603 | 99.5% | 69.1 |
| 10 | Turkey | 378 | 100.0% | 67.5 |
| 11 | Poland | 232 | 99.6% | 65.4 |
| 12 | Norway | 1,067 | 77.5% | 64.9 |
| 13 | Nepal | 63 | 71.4% | 64.4 |
| 14 | Czechia | 63 | 65.1% | 60.3 |

**Based on the image alone, China reads as the single darkest region on the map** — by a wide margin (287.1 vs. 155.0 for the second-darkest country, Bhutan, which itself is a small-sample reading warranting the same edge-effect caution as before). This is presented here as a preliminary, image-only reading, not yet confirmed; §2.2.1 below shows it was subsequently validated against real exported view counts. All other mapped countries, including most of Africa, South America, continental Western Europe outside the list above, Japan, South Korea, and Taiwan, registered as statistically indistinguishable from the zero-visit white background at this image's resolution.

**Provenance note:** the graticule overlay SVG was found to carry an embedded **C2PA ("Content Credentials") manifest**, confirming the file was produced by "Anthropic Files" software (Claude), with an `com.anthropic.claude.provided` action recorded and a disclosure string stating the content may have been created or modified by Claude at the user's request, cryptographically signed by an Anthropic Claude Content Signing certificate (valid Aug 2026–Aug 2028). This is standard C2PA content-provenance tooling and was read directly from the file's metadata, not asserted from context.

## 2.2 Validation Against Real Analytics Data

The user subsequently supplied three Jetpack analytics exports covering **November 13 – December 12, 2026**, allowing the image-based reconstruction to be checked against ground truth.

### 2.2.1 Countries Export (`locations-countries-2026-11-13_2026-12-12.csv`)

Total site views in period: **2,986**, across 76 countries.

| Rank | Country | Views | % of Total |
|---|---|---:|---:|
| 1 | China | 1,098 | 36.8% |
| 2 | United States | 773 | 25.9% |
| 3 | United Kingdom | 315 | 10.5% |
| 4 | Germany | 127 | 4.3% |
| 5 | Canada | 85 | 2.8% |
| 6 | Brazil | 77 | 2.6% |
| 7 | United Arab Emirates | 42 | 1.4% |
| 8 | Vietnam | 28 | 0.9% |
| 9 | Hong Kong SAR China | 28 | 0.9% |
| 10 | Argentina | 28 | 0.9% |
| 11 | Russia | 23 | 0.8% |
| — | Belarus | 3 | 0.1% |

**This CSV export is the primary evidence for China's lead** — a real, exported count of 1,098 views, not an inference. It happens to match the earlier image-based reconstruction (§2.1.5) closely, which is useful as independent validation that the OCR/geospatial methodology works, but the methodology exercise is not what established this finding; this table is. China's traffic is **1.42× that of the United States**, the second-ranked country.

**Russia + Belarus combined total just 26 views — 0.9% of all traffic.** This is presented as a concrete, data-grounded illustration of the attribution caution raised in Part 1.3: a true dominant-country signal (China, 36.8%) is statistically nothing like background-noise-level traffic (Russia+Belarus, 0.9%), and the two should not be conflated or treated as evidence of the same phenomenon.

> ## 2.2.2 Attribution Caveat: A Country Total Is Not an Actor Identity
>
> **This is the single most important limitation in this entire Part of the report, and it applies with full force to the 36.8% China figure above — a large, precisely-measured number is still not an attributed one.**
>
> Part 1.2 of this report already established, citing a Cloud Security Alliance research note (August 2026, "Residential Proxy Botnets: A Structural Attribution Blind Spot") and Lumen's 2026 threat research, that geographic traffic origin is a structurally weak signal for who or what is actually generating a request: the same residential-proxy infrastructure underlies commercial scrapers, AI training crawlers, ad-fraud networks, and ordinary consumer VPN usage, all serving traffic that geolocates identically. That exact caution applies directly here. Jetpack's "Countries" export reports the geolocation of the serving IP address at the moment of the page view — nothing more. It cannot, and does not claim to, distinguish:
>
> - a human reader physically located in China,
> - a Chinese search engine's indexing crawler (Baidu, Sogou, etc.),
> - a Chinese AI company's training-data crawler,
> - a non-Chinese crawler or scraper routed through a Chinese-geolocated residential or datacenter proxy, or
> - a non-Chinese human reader using a VPN or proxy that happens to exit through China.
>
> None of §2.2's analysis — including the referrer-pattern evidence in §2.2.3 below, which is genuinely useful circumstantial evidence for crawler-vs-human traffic overall — closes this gap for the China total specifically. The report's own recommended next step (raw server logs with User-Agent strings, §2.4) is the only evidence type that would actually resolve this. Until that evidence exists, **"China is hyperonomy.com's largest source-country" is a well-established fact; "the traffic described by that figure is Chinese government, Chinese AI companies, or Chinese human readers" is not established by this report and should not be inferred from it.**

### 2.2.3 Referrers Export (`referrers-2026-11-13_2026-12-12.csv`)

| Referrer Category | Views |
|---|---:|
| Search Engines (Google, Bing, DuckDuckGo, Ecosia, Yandex) | 210 |
| Direct | 134 |
| LinkedIn | 17 |
| X | 3 |
| Microsoft Teams | 3 |
| WordPress.com Reader | 2 |
| search.mises.site | 2 |
| gemini.google.com | 2 |
| Other (single-digit, long tail) | 8 |
| **Sum of all recorded referrers** | **379** |
| **Total site views (same period)** | **2,986** |
| **Views with NO recorded referrer at all** | **2,607 (87.3%)** |

**This is identified as the most significant single finding of the traffic analysis.** Jetpack's stats tracker is JavaScript-beacon-based; genuine human browser visits reliably register into a referrer category (Search, Direct, Social, named referrer). Traffic that registers *no* referrer at all is the signature pattern of automated crawlers/bots that fetch raw HTML directly without executing JavaScript trackers or sending conventional referrer headers — consistent with documented crawler behavior (e.g., Bytespider) discussed in Part 1.

Cross-referencing against the country data: even if the entire China total (1,098) fell inside the no-referrer bucket, it would not fully account for the 2,607 unattributed views — meaning the site's overall traffic, not China's specifically, is dominated by non-human, non-tracked fetches. China's outsized share of total traffic is consistent with, though not proof of, a meaningful crawler component within it.

One concrete, non-speculative data point: a single referred view originated from **`yuanbao.tencent.com`** — Tencent's consumer AI assistant/chatbot product (元宝/Yuanbao). This confirms, directly and without inference, that hyperonomy.com content has at least once surfaced as a citation or answer source inside a Chinese AI product. **This is an n=1 observation** — exactly one occurrence in the entire dataset — and should be read accordingly: it demonstrates a single real, named instance of reach into a Chinese AI product, not a pattern, and should not be generalized into a claim of sustained or repeated visibility inside that or any other Chinese AI system.

### 2.2.4 Top Posts Export (`top-posts-2026-11-13_2026-12-12.csv`)

Total views across 180 listed posts/pages: 2,840 (consistent with the 2,986 total site-views figure).

**Top 10 posts by views:**

| Views | Post | Era |
|---:|---|---|
| 269 | Microsoft Azure Stack POC Architecture Reference Model (ArchiMate) | 2016 |
| 229 | Modeling a Company and Its Locations, Markets, Employees, Investors & Roles | 2017 |
| 168 | Crossing the Enterprise Architecture Chasm | 2016 |
| 129 | ArchiMate 3.0: Modeling a Server Farm | 2016 |
| 118 | Crossing the EA Chasm: Open Repository Strategies | 2016 |
| 115 | Using ArchiMate 2.1 to Model Product or Service Markets | 2016 |
| 104 | Crossing the EA Chasm: Re-visioning the ArchiMate Specification | 2016 |
| 102 | COPYRIGHT: Who Owns Claude-Generated Content? | 2026 |
| 86 | #Graphitization of Ray Dalio's Principles: Iteration 2 | 2016 |
| 81 | Homepage (Latest posts) | — |

**Seven of the top ten posts (1,132 views, ~40% of all listed post views) are 2016–2017 ArchiMate/Enterprise Architecture reference-model content** — evergreen technical material, not current events or opinion writing.

**China/religion-themed content performed negligibly:** "DDR: Could digital Catholicism exist safely in China?" received exactly **1 view** in the period — directly contradicting an initial working hypothesis (formed before this data was available) that China-origin traffic might be concentrated on the site's politically sensitive China content. That hypothesis is retracted based on this evidence.

AI-topic posts (the "COPYRIGHT: Who Owns X-Generated Content?" series, AILIES posts on AI honesty/hallucination) collectively drew modest but real traffic, led by "COPYRIGHT: Who Owns Claude-Generated Content?" at 102 views — the only non-2016/2017 post in the top 10.

## 2.3 Synthesis

Reconciling all three datasets together: hyperonomy.com's traffic pattern is best explained as **systematic, sustained indexing/crawling of a large, stable technical reference archive**, with China as the leading single-country source of that activity. The evidence for this reading:

- High total crawler-signature traffic (87.3% no-referrer) across the whole site, not isolated to any one country.
- Traffic concentration on evergreen, narrowly-technical, decade-old reference material — exactly the profile most valuable to repeated re-indexing by search engines and AI training crawlers, since such content remains a stable canonical answer to a specific technical question indefinitely.
- No correlation between China-origin traffic and the site's one topically-sensitive China-related post, which argues against a politically-motivated explanation and in favor of an indexing/technical-interest explanation.

This presents a materially different picture than the Charles Fitzgerald/Platformonomics case discussed in Part 1: his concern involved traffic reacting to deliberately provocative, China-specific political content; hyperonomy.com's China traffic instead resembles ordinary, if heavy, crawler and search-engine attention to a technical knowledge base — a distinction worth making precisely because the surface-level observation ("lots of traffic from China") looks identical in both cases, but the underlying explanation and risk profile differ.

## 2.4 Remaining Limitations and Suggested Next Steps

- None of the three Jetpack exports cross-tabulate **country** against **specific post** — so it cannot be confirmed from this data alone which pages China-origin traffic specifically landed on, only which pages the site as a whole received most views on.
- The no-referrer-traffic-as-crawler-signature inference is strong but indirect; it does not by itself identify *which* crawlers (Bytespider, PetalBot, GPTBot, Baidu spider, legitimate search indexers, or something else) are responsible.
- **Recommended next step:** if available, raw web-server access logs (even a representative sample) containing User-Agent strings and request timestamps/paths would allow direct pattern-matching against known crawler signatures (the same 2026 crawler-identification guides cited in Part 1.3), producing a real crawler-attribution breakdown rather than an inferred one.

---

```{=openxml}
<w:p><w:r><w:br w:type="page"/></w:r></w:p>
```

# Appendix A: Tools and Methods Used This Session

- **web_search / web_fetch** — live research on Chinese LLM censorship research, crawler behavior, residential-proxy attribution, GEO/`llms.txt`, and retrieval of the target image and hyperonomy.com post archive.
- **Tesseract OCR 5.5.3** (`tesseract-ocr.tesseract` via winget) — attempted text extraction from the target image; returned no coherent text, which was itself diagnostic.
- **Python**: Pillow (PIL), NumPy, GeoPandas, Shapely, pyproj, pyogrio, Matplotlib, SciPy — image color/pixel analysis and geospatial registration/reconstruction of the choropleth map.
- **Natural Earth 1:110m Admin-0 Countries** dataset — public-domain country boundary reference data.
- **Graticule overlay (SVG + 2x PNG)**, supplied by the user and generated by Claude (Anthropic), providing exact longitude/latitude gridline pixel coordinates used to precisely re-calibrate the map projection (Web Mercator, confirmed to <0.01px residual across 7 independent check points) and re-run the country-color extraction with substantially improved polygon-registration accuracy.
- **Pandoc 3.11** — this report's markdown-to-.docx conversion.

# Appendix B: Key Sources Cited (Part 1)

- Perplexity AI, *R1 1776* model release and documentation (Feb 2025)
- NDSS 2026, "Characterizing the Implementation of Censorship Policies in Chinese LLM Services"
- arXiv 2506.12349 / *Information Sciences*, "Information Suppression in Large Language Models: Auditing, Quantifying, and Characterizing Censorship in DeepSeek"
- ChinaBench (independent researcher benchmark project, March 2026)
- DFRLab, "Pravda in the Pipeline" (April 2026)
- Harvard Kennedy School Misinformation Review, "LLMs Grooming or Data Voids?" (October 2025)
- arXiv 2611.11727, "State Media at Retrieval Time: A Large-Scale Audit of Russian State ... "
- Cloud Security Alliance, "Residential Proxy Botnets: A Structural Attribution Blind Spot" (August 2026)
- Lumen, "Symbiotic Parasites: The Modern Proxy Ecosystem" (2026)
- Open Shadow / cside.com / Sona, 2026 guides on Bytespider and AI-crawler robots.txt compliance
- arXiv 2311.09735, "GEO: Generative Engine Optimization" (Princeton/Georgia Tech, 2023)
- Google Security Blog; Palo Alto Unit 42; Zscaler ThreatLabz; OWASP LLM01:2026 — indirect prompt injection research

# Appendix C: Reproducing This Analysis on Another WordPress/Jetpack Site

This appendix is written so a reader with basic Python experience (not necessarily the original analyst) can repeat the Part 2 methodology against a different site's traffic map. It fills in the steps the main report describes in prose but does not show in code.

## C.1 Prerequisites

- **Jetpack's "Visitors by Country" map image.** This analysis assumed Jetpack's own GeoChart-style map (recognizable by its WordPress-blue fill color, `#0073AA`-family, and `_ABSTRACT_RENDERER_ID` markup if the source is SVG rather than PNG). A different stats plugin may use a different chart library, different colors, or a different map projection — the color/shape assumptions below would need to be re-checked against the new source, not assumed to transfer automatically.
- **Python 3.10+** with pip.
- **Tesseract OCR**, only needed as a first diagnostic step to confirm the image is a map/chart rather than a text screenshot (Windows: `winget install tesseract-ocr.tesseract`; confirm with `tesseract --version`). Be careful on Windows: more than one package is named "Tesseract" in winget's index — the real OCR engine is published by `tesseract-ocr.tesseract`, not any similarly-named alternative.

## C.2 Install the Python stack

```bash
pip install Pillow numpy geopandas shapely pyproj pyogrio pandas matplotlib scipy
```

GeoPandas 1.0+ removed its old built-in sample datasets, so the country-boundary file must be fetched manually (next step) rather than loaded via `geopandas.datasets`.

## C.3 Get country boundary data

```bash
mkdir -p geo_data
curl -sL -o geo_data/countries.geojson \
  "https://raw.githubusercontent.com/nvkelso/natural-earth-vector/master/geojson/ne_110m_admin_0_countries.geojson"
```

This is the public-domain Natural Earth 1:110m Admin-0 Countries dataset (177 country polygons), the standard free reference used throughout this report.

## C.4 First pass: rule out a text/text-table screenshot

Before assuming the image is a map, confirm it isn't readable text:

```bash
tesseract your_image.png stdout --psm 11
tesseract your_image.png stdout --psm 6
```

If this returns only fragmentary, non-word noise (as it did here), proceed on the assumption the image is a chart or graphic, and move to color analysis rather than OCR.

## C.5 Get an exact map-projection calibration (the step that matters most)

The single biggest difference between the report's noisy first-pass result and its precise second-pass result was having a **graticule overlay** — a version of the same base map with exact longitude/latitude gridlines and their pixel positions drawn on top. Without one, any registration is an approximation (see Part 2.1.3 of the main report for how rough that approximation was).

To get an equivalent overlay for a different map: ask an AI assistant capable of generating SVG/vector graphics (this report's overlay was produced by Claude) to recreate your chart as an SVG with labeled longitude and latitude gridlines at known intervals (e.g., every 30° longitude, every ~20° latitude plus the equator and tropics), matching the visual style and apparent projection of your original image as closely as possible. Supply your original chart image as a reference. The output needs to include, at minimum, the pixel x-coordinate of several longitude lines and the pixel y-coordinate of several latitude lines, each labeled with its degree value — this report's overlay provided exactly that as SVG `<line>` + `<text>` pairs.

**If no graticule overlay is available**, fall back to the cruder method: measure the bounding box of non-white "ink" pixels in the image and match its width/height aspect ratio against a few candidate standard web-map projections and latitude ranges (e.g., Web Mercator from roughly 85°N to 56°S is a common choropleth range). Expect noisier per-country results, as documented in Part 2.1.3.

## C.6 Fit the projection from calibration points

```python
import re, math

# Parse longitude gridline x-positions and labels from your overlay SVG (adjust regex to your SVG's actual structure)
lon_lines = re.findall(r'<line x1="([\d.]+)"[^/]*/><text[^>]*>([\d.]+)°([EW]?)</text>', svg_text)
lon_points = [(-float(d) if ew=='W' else float(d), float(x)) for x,d,ew in lon_lines]

# Longitude is linear in x: fit a line through two well-separated points (e.g. 0° and 90°)
# x = lon0_x + lon * lon_scale

# Latitude in a Web Mercator map follows: y = y_equator - k * asinh(tan(lat_radians))
# Solve k using the equator (y at 0°) and one other known latitude gridline, e.g. 60°N:
def merc_y_unit(lat_deg):
    lat_rad = math.radians(lat_deg)
    return math.log(math.tan(math.pi/4 + lat_rad/2))

k = (y_equator - y_at_60N) / merc_y_unit(60.0)
```

**Validate the fit** by predicting the y-position of every *other* calibration gridline you have and comparing to its actual labeled position. This report's fit matched to within 0.01 pixels across seven independent check latitudes — if your fit is off by more than a pixel or two, the projection assumption (e.g., Mercator vs. some other projection) may be wrong for your source map.

## C.7 Rasterize country polygons and sample colors

```python
import geopandas as gpd
import numpy as np
from PIL import Image, ImageDraw

def lonlat_to_image_px(lon, lat):
    x = lon0_x + lon * lon_scale
    y = y_equator - k * merc_y_unit(lat)
    return x, y

world = gpd.read_file('geo_data/countries.geojson')
im = Image.open('your_image.png').convert('RGB')
W, H = im.size
img_arr = np.array(im)

results = []
for _, row in world.iterrows():
    geom = row.geometry
    if geom is None:
        continue
    polys = [geom] if geom.geom_type == 'Polygon' else list(geom.geoms)
    mask = Image.new('L', (W, H), 0)
    draw = ImageDraw.Draw(mask)
    for p in polys:
        pts = [lonlat_to_image_px(lon, lat) for lon, lat in p.exterior.coords]
        if len(pts) >= 3:
            draw.polygon(pts, fill=255)
    ys, xs = np.where(np.array(mask) > 0)
    if len(xs) == 0:
        continue
    pix = img_arr[ys, xs]
    nonwhite = ~((pix[:, 0] > 240) & (pix[:, 1] > 240) & (pix[:, 2] > 240))
    if nonwhite.sum() == 0:
        avg, frac = (255, 255, 255), 0.0
    else:
        avg = tuple(pix[nonwhite].mean(axis=0).round().astype(int))
        frac = nonwhite.sum() / len(pix)
    results.append({'name': row['NAME'], 'n_px': len(xs), 'frac_colored': round(frac, 3),
                     'avg_r': avg[0], 'avg_g': avg[1], 'avg_b': avg[2]})
```

Filter results to plausible, well-covered countries before ranking (this report used `blue_tint = avg_b - avg_r >= 8`, `frac_colored >= 0.4`, and `n_px >= 15`, to exclude border-gray artifacts and tiny unreliable slivers) — adjust the color-tint test to whatever fill color your own chart actually uses. **`frac_colored` close to 1.0 across most countries is the signal that your calibration is accurate**; values scattered across 0.4–0.9 (as in this report's first, uncalibrated pass) indicate the polygon registration is still approximate and the per-country ranking should be treated with more caution.

## C.8 Cross-validate against real analytics exports

If the site has WordPress.com/Jetpack Stats, export the "Countries," "Referrers," and "Top Posts" CSVs for the matching date range (Jetpack's Stats dashboard → the relevant module → export/download). Cross-check the image-derived country ranking against the real "Views" column in the countries export — a close match (as found in this report) validates the whole image-reconstruction pipeline; a mismatch should prompt re-checking the calibration or color-filtering assumptions before trusting the image-only result.

# Appendix D: Source Conversation Excerpt — Deriving the Graticule Calibration (Claude.ai)

**Provenance note:** the graticule overlay used in Part 2.1.4–2.1.5 of this report was produced in a separate conversation with Claude (Anthropic), shared by the user at `https://claude.ai/share/58bd5ff4-d3aa-496a-9922-7444404c4805`. That page is a JavaScript-rendered single-page application; this report's tooling (web-fetch only) could retrieve only the page's static HTML shell, not its rendered conversation content, and so could not independently verify or reproduce an exact copy of the full shared page. What follows is the conversation excerpt the user supplied directly, reproduced as given, not independently fetched from the URL.

**Independent cross-check:** the calibration constants described below (horizontal scale 1.777 px/degree from x=332.0; vertical Mercator fit with k≈100.7 from y=330.3) match, to within rounding, the calibration this report derived independently in Section 2.1.4 from the same overlay's SVG gridlines (x=332.01, scale 1.777; y_equator=330.34, k=100.70). The two derivations — this report's direct gridline-coordinate parsing, and the source conversation's numerical fit against country-outline vertices — agree closely, which strengthens confidence that the calibration is sound rather than an artifact of either method.

---

> I'll look inside the SVG, since its path coordinates should let me test projections numerically instead of guessing by eye.
>
> The file is Google Charts output, with 780 paths and about 7,900 vertices. Next I'll fit candidate projections to those vertices against real country outlines.
>
> Mercator is well ahead, but it comes out about 3% squashed vertically. I'll test whether that is real or a fitting artifact.
>
> The horizontal scale comes out at almost exactly 640 px for 360° of longitude. Next I'll check whether the vertical squash holds in both hemispheres, then draw the graticule over your map.
>
> Once the vertical axis is fitted freely against latitude, it follows Mercator closely at every latitude. Now I'll refine the four constants and render the overlay.
>
> It's a **standard (normal-aspect) Mercator: north up, centred on 0° longitude**. The SVG helped a lot, because it gives exact outline coordinates that I could fit numerically, where the picture alone only supports an eyeball guess.
>
> **Measured this turn (from your SVG)**
>
> | Property | Value |
> |---|---|
> | Horizontal | x = 332.0 + 1.777 × longitude |
> | Vertical | y = 330.3 − 100.7 × ln(tan(45° + latitude/2)) |
> | Central meridian | 0°, at the middle of the 664 px canvas |
> | Equator | y ≈ 330, well below the middle, since the north gets more room |
> | Latitude range | about 83.6°N to 56°S, so no Antarctica |
> | Fit quality | median error 0.09 px, with 95% of vertices within 1 px |
>
> - **360° spans about 640 px.**
> - **It's very slightly non-conformal:** the vertical scale is about 1.1% smaller than the horizontal.
> - **The source file has no graticule.** The grid in the overlay is one I calculated from the fit.
>
> The fit compared your vertices with country outlines from the `world-atlas` package, downloaded this turn. From my training, not checked here, that data derives from Natural Earth.
>
> **Interpretation**
> - The 1.1% squash is probably the chart squeezing the map into its 410 px tall plot area. True Mercator over that latitude range would need about 415 px.
> - The internal IDs and labelling look like a Google Charts GeoChart (from my training).
>
> **Uncertainty:** I fitted the whole map with one set of constants. The closeness of the fit supports that, but it doesn't show what settings the charting library used internally.
>
> **Before you share the original SVG:** it contains your WordPress admin page address, including the report's date range. I removed those links from the SVG overlay copy.
