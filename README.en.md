# LYPDF

<img align="right" src="Resources/IconLibrary/schemes/violet/app-preview.png" width="88" alt="LYPDF icon">

**A Windows PDF reader for architecture, engineering and construction (AEC).** Use it to work with CAD and BIM exports and scanned drawings, from assembling a drawing set to reviewing designs, checking dimensions and issuing revisions.

Reading, markups, measurements and offline OCR run locally. These tools are available without an account or activation.

[简体中文](README.md) · [Private beta downloads](https://github.com/lingyu521/LYPDF/releases) · [Report an issue](https://github.com/lingyu521/LYPDF/issues)

## From incoming drawings to an issued set

```mermaid
flowchart LR
    A["Organize sheets"] --> B["Review and measure"]
    B --> C["Compare revisions"]
    C --> D["Issue deliverables"]
```

### Organize sheets

- **Rename single-sheet PDFs in batches.** Define the locations of the drawing number, title, revision and discipline for each sheet size. Select your own title-block scheme before extraction, then build filenames in `Discipline_Number_Revision_Title` order. Preview rotated sheets, run recognition in parallel and review the extracted fields row by row.
- **Index a compiled drawing set.** Extract title-block fields into a CSV drawing register or combine selected fields into bookmarks and page labels. A bookmark named with the drawing number and title helps a reviewer jump directly to the right sheet.
- **Read text in engineering drawings.** Search existing PDF text. For a scan or a CAD drawing without extractable text, use local OCR on the whole page or a selection. The bundled model was trained for SHX lettering commonly found in CAD drawings.

### Review and measure

- **Navigate large, multidisciplinary drawings.** Use tabs to switch between architectural, structural and building services sheets. Navigate with continuous scrolling, thumbnails and bookmarks, then adjust PDF layer visibility or show page line weights as needed. LYpdfium is based on Google PDFium. It renders the visible area in tiles at the requested zoom and caches rendered areas to reduce repeat work.
- **Leave review comments on the sheet.** Use revision clouds to identify a change, callouts to explain it, and fill patterns to distinguish areas. The markup list lets reviewers find and filter comments. Markups can carry an author and replies.
- **Check dimensions and quantities at drawing scale.** Calibrate against a known dimension and set the scale for the document or for individual pages. Snap to page geometry or markup control points. Measure straight and polyline lengths, horizontal and vertical projections, perimeters, areas and angles. Set metric or imperial units and display precision independently for lengths and areas.

### Compare revisions

Use the single-page PDF comparison tool to align the previous and current sheets, then distinguish the versions with multiply or screen blending. Pick a color preset or set the colors yourself. For example, find a changed wall, opening or service route in the overlay, then mark the new sheet with a revision cloud and callout. Export the comparison as a raster PDF or retain vector content in supported export modes.

### Issue deliverables

- **Assemble and split drawing sets.** Insert, replace and rotate pages, merge PDFs or split a set into single sheets named from page labels. Keep editable markups or flatten them in a delivery copy according to the recipient's needs.
- **Prepare drawing areas for issue.** Recolor selected layers or areas to identify the scope. To reference a detail on another sheet, paste a vector snapshot as a PDF markup.
- **Exchange markups with other reviewers.** Tests with Bluebeam Revu 20 covered round trips for 11 standard hatches, arcs and selected curve controls. The latest beta build also covers dragging endpoints, saving and reopening GAS, HW and a Chinese text line in Revu. Editability and regenerated appearance depend on the markup type, the receiving viewer's version and the fonts available to it. [Text-line test record in Simplified Chinese](docs/development/sarasa-text-line-compatibility.md) · [Release notes](docs/releases/1.0.0-beta.2.md)
- **Bring suitable PDF content back into CAD.** DWG and DXF export preserve vector geometry, layers and extractable text where possible, with sheet borders as the basis for the layout. Outlined lettering can be exported as vector geometry where paths are extractable. Images remain images, and results for complex objects depend on the drawing. [CAD export design notes](docs/adr/0006-cad-export-worker.md)

## Local batch processing and MCP

A connected agent can call the PDF tools you authorize through local MCP. For example, supply a folder and your own title-block scheme, review the proposed names, then copy the renamed PDFs to an authorized output folder. An external agent's handling of tool results depends on that agent and service's settings. [MCP guide in Simplified Chinese](docs/mcp/LYPDF-MCP使用说明书.md) · [Privacy notice](licenses/PRIVACY-NOTICE.md)

## Installation and updates

| Platform | Current beta coverage |
| --- | --- |
| **Windows 11 x64** | Verified installation, upgrade, launch, PDF opening and uninstallation. |
| **Windows 10 22H2 x64** | User compatibility testing. Results for the current installer depend on the actual PC. |

1. Sign in to GitHub with an account that has access to the repository. Get the Windows x64 installer, corresponding source ZIP and `SHA256SUMS.txt` from [private beta Releases](https://github.com/lingyu521/LYPDF/releases).
2. Save your work and close LYPDF before running setup. You can choose the installation folder. Setup checks the Microsoft Visual C++ x64 Runtime and Windows App Runtime 1.8 and downloads missing runtimes from Microsoft. Installation can run offline when both are present.
3. Use **Help → Check for updates** to check manually or enable the startup reminder. Checking a private release requires a GitHub token with read access to the repository. The download button opens the release page in your browser so you can download and run the installer.

## Checks before issuing drawings

- Calibrate against a known dimension before relying on a measurement. Print scaling, PDF vector precision and the snapped point all affect readings.
- Review extracted disciplines, drawing numbers, revisions, titles and page order. Use copies to check the results of batch operations such as merging, renaming and flattening.
- Retain digitally signed originals for signature verification. If a signature restricts editing, save an unsigned editing copy.
- Open the deliverable in the recipient's software and verify the page count, scale, layers, fonts and any markups they need to edit.

## Feedback and licensing

Open **Help → About → Report an issue**. Include the app version and build number, your Windows version, steps to reproduce and a sanitized sample you have permission to share. [GitHub Issues](https://github.com/lingyu521/LYPDF/issues)

The official desktop edition is free for personal, organizational and commercial use. Original desktop code the rights holder can license is offered under GPL-3.0-only. If you distribute a covered binary, provide its corresponding source or a qualifying way to obtain it under GPLv3. Third-party works and historical copies retain their respective terms.

[GNU GPLv3 text](LICENSE) · [Corresponding source](docs/legal/SOURCE-AVAILABILITY.md) · [Project licensing](docs/legal/PROJECT-LICENSING.md) · [Third-party notices](docs/legal/THIRD-PARTY-NOTICES.md) · [Build instructions](docs/development/publishing.md) · [Architecture decisions](docs/adr/README.md)

Author　王凌宇Lucian · 270350257@qq.com
