# LYPDF

<img align="right" src="Resources/IconLibrary/schemes/violet/app-preview.png" width="88" alt="LYPDF icon">

**A Windows PDF workspace for architecture, engineering and construction (AEC).** LYPDF aims to match the quality of Bluebeam Revu in drawing review, calibrated measurement and markup collaboration. Work with CAD and BIM exports and scanned drawings to prepare review sets, verify revisions and assemble drawings for issue.

Reading, markups, measurements and offline OCR run locally. These tools are available without an account or activation.

[简体中文](README.md) · [Private beta downloads](https://github.com/lingyu521/LYPDF/releases) · [Report an issue](https://github.com/lingyu521/LYPDF/issues)

[1 OCR engine](#paddleocr-ly-fine-tuned-edition) · [2.1 Title-block recognition and page navigation](#title-block-recognition-and-page-navigation) · **[2.2.1 Drawing markup gallery](#drawing-markups)** · [2.2.2 Markup management](#markup-management) · [2.3.1 PDF comparison](#compare-pdf-pages) · [2.4.1 Tinting and flattening](#tinting-and-flattening)

<a name="paddleocr-ly-fine-tuned-edition"></a>

## 1 PaddleOCR LY Fine-Tuned Edition

LYPDF bundles **PaddleOCR LY Fine-Tuned Edition** (`ppocrv6-shx-small`, model pack 0.4.0). The model is trained on SHX lettering common in CAD drawings and runs locally and offline with ONNX Runtime.

Run OCR on an entire scanned page or a selected area. For title blocks, LYPDF uses extractable PDF text where available and runs OCR on field regions as needed. The desktop app and local MCP tools share the same model. [Model and deployment notes in Simplified Chinese](docs/adr/0007-offline-ocr-and-model-packs.md)

<a name="aec-drawing-delivery-workflow"></a>

## 2 AEC drawing delivery workflow

![Export PDFs from CAD or BIM, prepare a review set and review the drawings. Approved drawings are issued, distributed and archived. If changes are requested, revise the source, export a new PDF, compare the revisions and return to review.](docs/assets/lypdf-aec-workflow.en.svg)

<a name="title-block-recognition-and-page-navigation"></a>

### 2.1 Title-block recognition and page navigation

- **Read title-block fields.** In **Title-block template definition**, set the regions for the drawing number, title, revision and discipline for each sheet size. In **Drawings → Export drawing set index**, choose your own scheme before extraction. Run recognition in parallel, preview and rotate sheets, and review the fields row by row. Export the checked register as CSV.
- **Create bookmarks and page labels in batches.** Check the pages to include in the register and choose **Generate Bookmarks** or **Generate page labels**. Pick the fields, their order and a separator, then preview the names before applying them. A bookmark named “Drawing number · Title” jumps to the corresponding sheet. A page label can show the drawing number on the thumbnail and name the single-sheet PDF when splitting a set.
- **Rename single-sheet PDFs in batches.** In **Rename single-page drawings**, extract the same fields using your selected scheme. Review the results, then apply the default `Discipline_Number_Revision_Title` naming format or choose your own.

<a name="review-drawings"></a>

### 2.2 Review drawings

- **Navigate large, multidisciplinary drawings.** Use tabs to switch between architectural, structural and building services sheets. Navigate with continuous scrolling, thumbnails and bookmarks, then adjust PDF layer visibility or show page line weights as needed. LYpdfium is based on Google PDFium. It renders the visible area in tiles at the requested zoom and caches rendered areas to reduce repeat work.

<a name="drawing-markups"></a>

#### 2.2.1 Drawing markups

Choose a tool from **Markups** or the markup toolbar and mark up the drawing directly. Select a markup to adjust its styling in the properties pane or drag its control points on the sheet.

These detail views come from an original community reading room drawing set. Each view includes the wall lines, door IDs, dimensions, or detail references needed to understand the markup. The markups were saved and read back through LYPDF.

[2.2.1.1 Revision clouds and notes](#revision-clouds-and-notes) · [2.2.1.2 Text review](#text-review) · [2.2.1.3 Shapes and fills](#shapes-and-fills) · [2.2.1.4 Lines and curves](#lines-and-curves) · [2.2.1.5 References and stamps](#references-and-stamps) · [2.2.1.6 Measurements](#measuring-drawings)

<a name="revision-clouds-and-notes"></a>

##### 2.2.1.1 Revision clouds and notes

| Tool | Architectural review use |
| --- | --- |
| **Revision cloud** | Circle a changed doorway, partition or detail. Draw a polygon and press `Enter` to close it, or hold `Ctrl` and drag a rectangle. Adjust the cloud intensity as needed. The original drawing stays visible inside the cloud. |
| **Cloud callout** | Combine a revision outline and a comment in one markup. For example, circle a door and add “Confirm door swing.” Move the text box to arrange the note while the cloud stays in place. |
| **Text callout** | Point to a threshold, a wall corner or a specific control point. Move the text box independently of the arrow tip. The landing can attach to any of the four sides and stays horizontal or vertical. |
| **Text box** | Add notes in open space on the sheet. Set the font, size, color, border, background, and horizontal and vertical alignment. Double-click to edit the text. |

![Two doorway details. A cloud callout encloses the D-02 seminar door and swing, and a leader points to the D-01 entrance transition.](docs/assets/lypdf-architect-plan-review.png)

*The cloud on A-101 encloses the D-02 opening and swing. The D-01 leader identifies the entrance transition and references detail 4/A-501.*

<a name="text-review"></a>

##### 2.2.1.2 Text review

Mark selectable PDF text with **Highlight** for key items, **Underline** for text to check, **Strikethrough** for proposed deletions, and **Squiggly** for questions or items to confirm. The mark follows the selected text's direction, which is useful in door and window schedules, finish schedules and drawing notes.

![Door schedule A-601 as marked for review. The notes use strikethrough, highlighting, underlining, and a squiggly line. The D-02 inset distinguishes the opening width from the clear width.](docs/assets/lypdf-architect-door-schedule.png)

*A-601 uses the door marks from the plan. D-02 has a 1000 mm opening and an 870 mm effective clear width at the illustrated frame and open leaf.*

<a name="shapes-and-fills"></a>

##### 2.2.1.3 Shapes and fills

- **Rectangle, ellipse and polygon.** Frame a straight wall segment or floor finish area with a rectangle, circle a window jamb with an ellipse, or trace an irregular finish boundary vertex by vertex with a polygon. Adjust the border and fill. Choose a pattern such as diagonal hatch, grid, brick or dots, then set its color, scale and opacity.
- **Revision cloud, freehand pen and text box.** Use a cloud to enclose a doorway revision, a pen stroke for a quick mark on a detail, and a text box to specify a finish alignment or edge condition.

![Exterior corner and entry finish details. An ellipse locates the window jamb, a rectangle marks the D-01 threshold, and a hatched polygon follows the entrance mat.](docs/assets/lypdf-architect-floor-finishes.png)

*A-102 shows the window jamb at left and the entry threshold and mat at right. The door swings remain legible through the fill.*

<a name="lines-and-curves"></a>

##### 2.2.1.4 Lines and curves

- **Line with arrow, polyline and text line.** Show the direction of travel with an arrow and draw a route with turns as a polyline. Adjust line width, dash style and endpoints. A text line repeats a custom label along a line or polyline, with settings for label spacing and the style and width of the connecting strokes.
- **Circular arc, elliptical arc and filled sector.** Trace a curved wall, mark an elliptical opening head, or show the area swept by a door. Drag control points to adjust the geometry. Add or remove vertices on polylines and polygons, and edit curved segments on supported polylines, polygons and cloud callouts.

![Six architectural markup details showing a corridor direction arrow, a polyline around a turn, a floor-finish limit, a circular wall, an elliptical window head, and the D-02 door swing.](docs/assets/lypdf-architect-circulation.png)

*The colored strokes and fill are markups saved to the PDF. The gray linework is the original architectural underlay.*

<a name="references-and-stamps"></a>

##### 2.2.1.5 References and stamps

- **Image and leader.** Insert a site photo, material sample or detail image, and use a leader to point to its location on the sheet.
- **Vector snapshot.** Paste a selected PDF region onto another page to review a plan alongside an enlarged detail. The snapshot retains supported vector content from the selection.
- **Custom stamp.** Use a PDF or image to create a stamp such as “For Review.” Save frequently used stamps in your local stamp library.
- **Link annotation.** Make a detail reference clickable and link it to another page in the same PDF or a web address.

![Entry threshold section A-501 with both finish levels aligned, a vector snapshot, an inserted detail image with a leader, and a coordination stamp.](docs/assets/lypdf-architect-threshold.png)

*Detail 4/A-501 shows the D-01 floor transition. The right column shows a vector snapshot and an image of that same section.*

<a name="measuring-drawings"></a>

##### 2.2.1.6 Measuring drawings

Calibrate with two points and a known dimension, or set a scale in **Measurement settings**. Set it for an entire document or page by page. Snapping helps pick points on drawing geometry and markup control points. Set metric or imperial units and display precision separately for lengths and areas. Lengths can round to `1`, `5` or `10 mm` for display while retaining the raw measurement.

Use **length, horizontal projection or vertical projection** to check dimensions, **polyline length** for a route, **closed perimeter or polygon area** for a closed boundary, and **three-point angle** for a turn. Each result is an editable markup with measurement properties in the properties pane.

![Enlarged seminar plan A-104 with clear dimensions at the inside wall faces and a measured room area. The right column includes a closed perimeter, a polyline length, and a three-point angle.](docs/assets/lypdf-architect-room-measurements.png)

*The clear dimensions on A-104 are 3415 × 3415 mm, giving a displayed area of 11.66 m². The perimeter uses the same closed boundary. The polyline and three-point angle are separate calibrated examples.*

<a name="markup-management"></a>

#### 2.2.2 Markup management

- **Select and arrange.** Use a selection rectangle or the lasso to select multiple markups. Group, align, lock and reorder supported objects. Use Format Painter to reuse styling or paste a markup in place. Eligible markups can be applied to selected pages from the context menu.
- **Track review comments.** Search, filter and sort the markup list at the bottom of the window. Select a row to locate its markup on the sheet. The list shows the type, author, creation time and page. Edit measurement categories and units directly in the list.
- **Record notes and replies.** Attach a note to a markup and add or delete replies under it. New markups and replies use your Windows username by default. Set an alternative author name in Settings. For issue sets, choose how to package the markups for the recipient. [Flattening](#tinting-and-flattening)
- **Link to a detail.** Use **Document → Links** to draw a link over a detail reference and jump to a page in the same PDF or to a web address. Use **Manage Links** to review, edit or delete link annotations.

<a name="compare-revisions-and-re-review"></a>

### 2.3 Compare revisions and re-review

When changes are requested, export a new PDF from CAD or BIM. Overlay the revised sheet with the previous review copy, verify each requested change, then submit the sheet for re-review.

<a name="compare-pdf-pages"></a>

#### 2.3.1 Compare PDF pages

Open **Document → Compare PDF Pages**. Set the older version as **A · Reference Document** and the revised version as **B · Comparison Document**. Each side can use an open document with its current edits or an external PDF. Match the drawing number and enter its page number on each side. Choose the alignment and colors, then select **Compare**. Use the controls at the top right to switch modes or revisit the settings.

| Page alignment | When to use it |
| --- | --- |
| **Center · Actual Size 1:1** | Centers both pages at their physical sizes. Use when the sheets share a drawing scale and a centered print layout. |
| **Scale to Fit · Fit B to A** | Scales B proportionally to fit within A's page. Use when the same drawing was output on different paper sizes. |
| **Top Left · Actual Size 1:1** | Keeps both physical page sizes and aligns their upper-left corners. Use when the two sheets share an upper-left print reference. |

Check fixed references such as the drawing border or grid lines before reading the colors. **The A color marks content only in the reference, the B color marks content only in the revision, and the blended color marks overlaps.** Choose a preset or set each color individually.

| Display mode | Overlap | Color presets (A / B) |
| --- | --- | --- |
| **Multiply** | Darker | Light blue / light orange, light red / light green, light violet / yellow-green |
| **Screen** | Lighter | Deep blue / ochre, burgundy / deep green, deep violet / olive green |

![A-101 seminar door D-02 in Rev 01, Rev 02, and the Multiply overlay. Violet marks the original door position and yellow-green marks the revised position.](docs/assets/lypdf-architect-door-comparison.png)

*D-02 moves 510 mm along the partition on a common plan reference, with its width and swing direction unchanged. The right panel was exported from LYPDF with the Light violet / yellow-green preset and a 0 mm difference threshold.*

**Difference threshold.** `0 mm` shows all differences. Increasing the threshold slightly can help nearby edges overlap when small differences in plot precision cause doubled lines. Return to `0 mm` to inspect fine changes closely.

**Export the comparison.** Use the **Document** menu to save the current comparison page as a separate PDF for review or archiving.

- **Raster PDF** uses the selected DPI and captures the color overlay with the current difference threshold. Use it to share a result for viewing.
- **Vector PDF** retains supported vector geometry for close inspection at high zoom and uses the chosen page alignment. The pixel-based threshold applies to the preview and raster export. Dense drawings can produce larger files that take longer to open, so a raster PDF can be more practical for recipients who only need to view the result.

<a name="prepare-the-issue-set-and-archive"></a>

### 2.4 Prepare the issue set and archive

Once the review is complete, check the sheet revisions, page order and drawing register before the authorized project team issues the set. Record the issue date, revisions and recipients. Keep the issued set and review records in the project archive.

<a name="tinting-and-flattening"></a>

#### 2.4.1 Tinting and flattening

- **Tint pages or layers.** In **Advanced Editing → Tinting**, choose the pages to process and preview a uniform color or a replacement for a specified source color. Use the **Layers** pane to limit tinting to selected unlocked layers.
- **Tint objects in an area.** **Tint enclosed objects** changes objects entirely inside the selection. **Tint touched objects** changes every intersecting object in full, including portions outside the selection.
- **Flatten markups.** Flatten the current document from **Markups**, or right-click a selected markup to flatten it. The visible appearance of supported markups is written into the `LY-Marks` layer and saved to the current PDF. You can flatten a delivery copy and keep the review file editable. Whole-document flattening can also remove eligible AutoCAD SHX helper annotations while retaining the visible lettering on the page.

<a name="assemble-the-deliverables"></a>

#### 2.4.2 Assemble the deliverables

- **Assemble and split drawing sets.** Insert, replace and rotate pages, merge PDFs or split a set into single sheets. To reference a detail on another sheet, paste a vector snapshot as a PDF markup.
- **Exchange markups with other reviewers.** Tests with Bluebeam Revu 20 covered round trips for 11 standard hatches, arcs and selected curve controls. The latest beta build also covers dragging endpoints, saving and reopening GAS, HW and a Chinese text line in Revu. Editability and regenerated appearance depend on the markup type, the receiving viewer's version and the fonts available to it. [Text-line test record in Simplified Chinese](docs/development/sarasa-text-line-compatibility.md) · [Release notes](docs/releases/1.0.0-beta.2.md)
- **Bring suitable PDF content back into CAD.** DWG and DXF export preserve vector geometry, layers and extractable text where possible, with sheet borders as the basis for the layout. Outlined lettering can be exported as vector geometry where paths are extractable. Images remain images, and results for complex objects depend on the drawing. [CAD export design notes](docs/adr/0006-cad-export-worker.md)

<a name="local-batch-processing-and-mcp"></a>

## 3 Local batch processing and MCP

A connected agent can call the PDF tools you authorize through local MCP. For example, supply a folder and your own title-block scheme, review the proposed names, then copy the renamed PDFs to an authorized output folder. An external agent's handling of tool results depends on that agent and service's settings. [MCP guide in Simplified Chinese](docs/mcp/LYPDF-MCP使用说明书.md) · [Privacy notice](licenses/PRIVACY-NOTICE.md)

<a name="themes-and-icon-styles"></a>

## 4 Themes and icon styles

Choose a theme in **File → Settings → Appearance and Fonts** or use **Theme** in the title bar. **System** follows the Windows light or dark setting.

| Interface theme | Palette |
| --- | --- |
| **Light** | Dark text on light surfaces for well-lit workspaces. |
| **Dark** | Light text on dark surfaces for reviewing drawings in low light. |
| **Cool Gray** | Blue-gray window and panel surfaces (`#323B41`, `#3F4951`) with pale blue selection and focus indicators (`#8AB4F8`). The window uses a solid backdrop. |

<a name="windows-11-screenshots"></a>

### 4.1 Windows 11 screenshots

The LYPDF 1.0.0-beta.2 start page on Windows 11, captured at the same window size in all three themes. Click an image to view it at full size.

| Light | Dark | Cool Gray |
| :---: | :---: | :---: |
| [<img src="docs/assets/screenshots/lypdf-theme-light.jpg" width="240" alt="LYPDF start page in the Light theme">](docs/assets/screenshots/lypdf-theme-light.jpg) | [<img src="docs/assets/screenshots/lypdf-theme-dark.jpg" width="240" alt="LYPDF start page in the Dark theme">](docs/assets/screenshots/lypdf-theme-dark.jpg) | [<img src="docs/assets/screenshots/lypdf-theme-cool-gray.jpg" width="240" alt="LYPDF start page in the Cool Gray theme">](docs/assets/screenshots/lypdf-theme-cool-gray.jpg) |

<a name="icon-schemes"></a>

### 4.2 Icon schemes

**Icon scheme** previews both the app icon and the PDF file icon. **Violet is the default. Coral, Ice Blue and Green are the three alternatives.** Saving applies the scheme to the LYPDF window and to PDF file icons associated with LYPDF.

|  | Violet (default) | Coral | Ice Blue | Green |
| --- | :---: | :---: | :---: | :---: |
| App icon | <img src="Resources/IconLibrary/schemes/violet/app-preview.png" width="54" height="54" alt="Violet App icon"> | <img src="Resources/IconLibrary/schemes/coral/app-preview.png" width="54" height="54" alt="Coral App icon"> | <img src="Resources/IconLibrary/schemes/ice-blue/app-preview.png" width="54" height="54" alt="Ice Blue App icon"> | <img src="Resources/IconLibrary/schemes/green/app-preview.png" width="54" height="54" alt="Green App icon"> |
| PDF file icon | <img src="Resources/IconLibrary/schemes/violet/pdf-preview.png" width="54" height="54" alt="Violet PDF file icon"> | <img src="Resources/IconLibrary/schemes/coral/pdf-preview.png" width="54" height="54" alt="Coral PDF file icon"> | <img src="Resources/IconLibrary/schemes/ice-blue/pdf-preview.png" width="54" height="54" alt="Ice Blue PDF file icon"> | <img src="Resources/IconLibrary/schemes/green/pdf-preview.png" width="54" height="54" alt="Green PDF file icon"> |

<a name="installation-and-updates"></a>

## 5 Installation and updates

| Platform | Current beta coverage |
| --- | --- |
| **Windows 11 x64** | Verified installation, upgrade, launch, PDF opening and uninstallation. |
| **Windows 10 22H2 x64** | User compatibility testing. Results for the current installer depend on the actual PC. |

1. Sign in to GitHub with an account that has access to the repository. Get the Windows x64 installer, corresponding source ZIP and `SHA256SUMS.txt` from [private beta Releases](https://github.com/lingyu521/LYPDF/releases).
2. Save your work and close LYPDF before running setup. You can choose the installation folder. Setup checks the Microsoft Visual C++ x64 Runtime and Windows App Runtime 1.8 and downloads missing runtimes from Microsoft. Installation can run offline when both are present.
3. Use **Help → Check for updates** to check manually or enable the startup reminder. Checking a private release requires a GitHub token with read access to the repository. The download button opens the release page in your browser so you can download and run the installer.

<a name="checks-before-issuing-drawings"></a>

## 6 Checks before issuing drawings

- Calibrate against a known dimension before relying on a measurement. Print scaling, PDF vector precision and the snapped point all affect readings.
- Review extracted disciplines, drawing numbers, revisions, titles and page order. Use copies to check the results of batch operations such as merging, renaming and flattening.
- Retain digitally signed originals for signature verification. If a signature restricts editing, save an unsigned editing copy.
- Open the deliverable in the recipient's software and verify the page count, scale, layers, fonts and any markups they need to edit.

<a name="feedback-and-licensing"></a>

## 7 Feedback and licensing

Open **Help → About → Report an issue**. Include the app version and build number, your Windows version, steps to reproduce and a sanitized sample you have permission to share. [GitHub Issues](https://github.com/lingyu521/LYPDF/issues)

The official desktop edition is free for personal, organizational and commercial use. Original desktop code the rights holder can license is offered under GPL-3.0-only. If you distribute a covered binary, provide its corresponding source or a qualifying way to obtain it under GPLv3. Third-party works and historical copies retain their respective terms.

[GNU GPLv3 text](LICENSE) · [Corresponding source](docs/legal/SOURCE-AVAILABILITY.md) · [Project licensing](docs/legal/PROJECT-LICENSING.md) · [Third-party notices](docs/legal/THIRD-PARTY-NOTICES.md) · [Build instructions](docs/development/publishing.md) · [Architecture decisions](docs/adr/README.md)

Author　王凌宇Lucian · 270350257@qq.com
