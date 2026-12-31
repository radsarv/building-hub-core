# 0008 — Render statements with SkiaSharp and HarfBuzzSharp

- **Status:** accepted
- **Date:** 2026-12-11
- **Deciders:** Project owner
- **Requirements:** R-0014

## Context

Statements are needed as a 1080 px PNG and an A4 PDF with correctly shaped Persian text. QuestPDF's community licence has a revenue limit that conflicts with AGPL users' freedoms.

## Options considered

1. **SkiaSharp + HarfBuzzSharp (MIT)** — Good: small, fast, no browser. Bad: layout is drawn in code; mixed-direction text needs our own reordering.
2. **Headless Chromium via Playwright** — Good: HTML templates, perfect text. Bad: +300–400 MB image, heavy memory.
3. **QuestPDF** — Rejected: licence.

## Decision

Option 1, with layouts that keep numbers, dates and references in separate cells, a small bidirectional run splitter, and golden-image tests.

## Consequences

Milestone 0 spike must prove Persian shaping and Linux native libraries in the Debian-based image. Revisit (option 2) if mixed-direction text cannot be made reliable.

Spike result, 2026-12-11: passed ([findings](../plan/spikes/m0-6-statement-rendering.md)). The official .NET 10 images are Ubuntu 24.04, not Debian; the glibc requirement holds and the tags are pinned to `10.0-noble`.

Built in step 5.3 of M5 (2026-12-31): two layouts over one pen, `PictureLayout` (a list in large text, 1080 px) and `PageLayout` (A4 tables; a debt stays on one page), with lines wrapped at spaces and the QR code drawn from QRCoder's modules (ADR 0016). HarfBuzz is called directly instead of through `SKShaper`, which takes no font features.
