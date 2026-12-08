# LYPDF

LYPDF is a Windows PDF reader for engineering drawings and everyday documents. Review multiple drawings, mark them up, take calibrated measurements, organize drawing sets and export suitable content to CAD. Reading, annotations, measurements and offline OCR require no account or activation.

[简体中文](README.md) · [Private beta downloads](https://github.com/lingyu521/LYPDF/releases) · [Report an issue](https://github.com/lingyu521/LYPDF/issues)

## Core features

| Workflow | Available tools |
| --- | --- |
| **Read and review** | Tabs, continuous scrolling, thumbnails, bookmarks, page labels and text search. Zoom and pan vector drawings and show or hide PDF layers. |
| **Annotate** | Shapes, revision clouds, callouts, freehand ink and text markup. Manage styles, authors and replies in the markup list. |
| **Measure drawings** | Calibrate the drawing scale and measure distances, perimeters, areas and angles. Snap to page content and set separate units and precision for lengths and areas. |
| **Organize drawing sets** | Define title-block templates for different sheet sizes. Extract drawing numbers, titles, revisions and disciplines for batch renaming, drawing registers, bookmarks and page labels. Offline OCR can read text from scanned drawings. |
| **Edit and deliver** | Insert, replace, rotate, merge and split pages. Compare two PDF pages, export the result or convert drawable content to DWG or DXF. Export keeps extractable PDF text editable where possible. |
| **Automate locally** | Connect an agent through local MCP and call PDF tools within configured folder and output permissions. See the [MCP guide in Simplified Chinese](docs/mcp/LYPDF-MCP使用说明书.md). |

LYPDF uses LYpdfium, a maintained derivative of Google PDFium. Tiled rendering and caching reduce repeated work while zooming and panning engineering drawings.

## Compatibility and installation

| Platform | Current beta coverage |
| --- | --- |
| **Windows 11 x64** | Developer verification covers installation, launch, opening PDFs and upgrades. |
| **Windows 10 22H2 x64** | User compatibility testing. Results for the current installer depend on the actual PC. |

1. Sign in with a GitHub account that has access to the repository. Get the Windows x64 installer, corresponding source ZIP and `SHA256SUMS.txt` from [private beta Releases](https://github.com/lingyu521/LYPDF/releases).
2. Save your work and close all LYPDF windows before running the installer. You can choose the installation folder. Setup checks the Microsoft Visual C++ x64 Runtime and Windows App Runtime 1.8. It downloads missing runtimes from Microsoft. Installation can run offline when both are present.
3. Use **Help → Check for updates** to check manually or enable the startup reminder. Checking a private release requires a GitHub token with read access to the repository. The download button opens the release page in your browser.

## Working with PDFs

- Keep a copy before editing or batch processing. Review the resulting filenames, layers, markups and page count before delivering files.
- Calibrate measurements with a known drawing dimension and check the scale and units. Printing scale, vector precision and snapping can affect measurements.
- Keep digitally signed originals for signature verification. If editing is restricted by the signature, save an unsigned editing copy. Select the title-block template before batch extraction and review OCR results.
- Verify drawings and PDFs in the recipient's software. Readers and CAD applications can handle fonts, layers and annotation appearances differently.

## Feedback and licensing

Choose **Help → About → Report an issue** to open [GitHub Issues](https://github.com/lingyu521/LYPDF/issues). Include the app version and build, Windows version, steps to reproduce and a sanitized sample where possible.

The official desktop edition is free for personal, organizational and commercial use. Original desktop code the rights holder can license is offered under GPL-3.0-only. If you distribute a covered binary, provide its corresponding source or a qualifying way to obtain it under GPLv3. Third-party works and historical copies retain their respective terms.

[GNU GPLv3 text](LICENSE) · [Corresponding source](docs/legal/SOURCE-AVAILABILITY.md) · [Project licensing](docs/legal/PROJECT-LICENSING.md) · [Third-party notices](docs/legal/THIRD-PARTY-NOTICES.md) · [Privacy notice](licenses/PRIVACY-NOTICE.md) · [Build instructions](docs/development/publishing.md) · [Release record](docs/releases/1.0.0-beta.2.md) · [Architecture decisions](docs/adr/README.md)

Author　王凌宇Lucian · 270350257@qq.com
