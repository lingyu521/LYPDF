# LYPDF

<img align="right" src="Resources/IconLibrary/schemes/violet/app-preview.png" width="88" alt="LYPDF icon">

**[Download LYPDF 1.0.0-beta.13 for Windows x64](https://github.com/lingyu521/LYPDF/releases/download/v1.0.0-beta.13/LYPDF-1.0.0-beta.13-setup.exe)**

[Build 1798648982214](https://github.com/lingyu521/LYPDF/releases/tag/v1.0.0-beta.13) · [Corresponding source ZIP](https://github.com/lingyu521/LYPDF/releases/download/v1.0.0-beta.13/LYPDF-1.0.0-beta.13-GPLv3-726afa087c42-source.zip) · [SHA-256 checksums](https://github.com/lingyu521/LYPDF/releases/download/v1.0.0-beta.13/SHA256SUMS.txt) · [Previous public beta.12](https://github.com/lingyu521/LYPDF/releases/tag/v1.0.0-beta.12)

**Permanent download links maintained by the author** (mirror versions may vary)

| Mirror | Access code |
| --- | --- |
| [Tencent Weiyun](https://share.weiyun.com/Jto6Msfq) | `cw6pvv` |
| [Baidu Netdisk](https://pan.baidu.com/s/1Fm0P_mD_oFcuZo6rZ3fReQ?pwd=6yy6) | `6yy6` |

The beta installer is unsigned. For downloads from any source, check the version and verify the installer against `SHA256SUMS.txt` for the same build on GitHub.

**[Upgrading to beta.13](docs/releases/1.0.0-beta.13.md#english)**

If you use beta.12 or earlier, install beta.13 first to keep receiving beta notifications in Help → Check for updates. Both beta.13 entries on GitHub provide the same installer. Install it once. Starting with beta.14, each build will have one GitHub Release.

**[Feature highlights for users upgrading from beta.10](docs/releases/1.0.0-beta.12.md#english)**

- **Remember the drawing number but forgot the folder?** Press Ctrl+Shift+F to find local PDFs by file name, path or pinyin initials. Ctrl+Enter keeps the results open while you compare revisions. The index contains file metadata and paths only.
- **Review on two screens.** Press Ctrl+Shift+J to find a sheet within a PDF. Move the annotation list to a second display, check each issue and export the results to Excel.
- **Send just the sheets you need.** Extract pages by number, bookmark or page label. The original pages stay in place by default. Preview watermark removal before deciding whether to remove associated links.
- **Work with large drawings.** Improvements cover dense linework, continuous zoom and text editing. The beta.12 update also fixed crashes when opening or paging through some PDFs containing JPEG images.

**A Windows PDF workspace for architecture, engineering, and construction (AEC).** LYPDF aims to deliver a professional drawing review experience comparable to Bluebeam Revu, with markups, calibrated measurement, revision comparison, and issue preparation. It works with CAD and BIM exports and scanned drawings. Reading, markup, measurement, and offline OCR run locally.

[简体中文](README.md) · [All releases](https://github.com/lingyu521/LYPDF/releases) · [Report an issue](https://github.com/lingyu521/LYPDF/issues)

![LYPDF in Cool Gray on Windows, showing the sample reading room drawing set with a doorway review note and example measurements.](docs/assets/screenshots/lypdf-review-cool-gray.en.png)

**Contents**

[1 OCR](#paddleocr-ly-fine-tuned-edition) · [2 AEC delivery](#aec-drawing-delivery-workflow) · [3 PDF editing](#pdf-editing) · [4 PDF reading](#pdf-reading) · [5 Drawing review](#drawing-review)

[6 Measurement](#engineering-measurement) · [7 Snapping](#snapping) · [8 Comparison](#drawing-comparison) · [9 Hyperlinks](#hyperlinks) · [10 Conversion](#format-conversion)

[11 Batch tools and MCP](#local-batch-processing-and-mcp) · [12 Themes and icons](#themes-and-icon-styles) · [13 Installation](#installation-and-updates) · [14 Delivery checks](#checks-before-issuing-drawings) · [15 Feedback and license](#feedback-and-licensing)

<a name="paddleocr-ly-fine-tuned-edition"></a>

Developer documentation in Chinese · [Product requirements](docs/MASTER.md) · [Status and verification scope](docs/STATUS.md) · [Engineering changes](docs/CHANGELOG.md) · [Build the offline handbook](docs/development/publishing.md)

## 1 PaddleOCR LY Fine-Tuned Edition

<a name="recognize-shx-lettering-in-cad-drawings"></a>

### 1.1 Recognize SHX lettering in CAD drawings

Try `Ctrl+F` first. LYPDF searches AutoCAD SHX comments directly and marks matching results with `SHX`. Conversion adds searchable hidden text for other viewers. Removing the comments without converting them may make the lettering unsearchable.

LYPDF includes PaddleOCR LY Fine-Tuned Edition (`ppocrv6-shx-small`, model pack 0.4.0). Trained on SHX lettering commonly found in engineering drawings, the model runs locally and offline through ONNX Runtime. It can recognize outlined lettering in a PDF and identifiers or titles in scanned drawings. For title blocks, LYPDF first extracts available PDF text and uses OCR on the defined field regions when needed. The desktop app and local MCP share this model. [Model and deployment notes in Simplified Chinese](docs/adr/0007-offline-ocr-and-model-packs.md)

<a name="recognize-a-whole-page-or-a-region"></a>

### 1.2 Recognize a whole page or a region

Open the **OCR** menu and choose **Recognize Current Page** or **Recognize Text in Region**. Select a region for a title block, schedule, or revision table. Check drawing numbers, revision marks, and discipline codes against the page when the scan is faint, low-resolution, or contains similar-looking characters.

Current-page OCR shows progress and can be canceled. When it finishes, you can select text on the drawing and keep the results as you change pages. Use **Save** or **Save As PDF** to embed an invisible text layer that other PDF readers can select and copy. **OCR → Remove OCR text layer** removes only the text added by LYPDF on the current page or all pages. Save the PDF to keep the change.

<a name="aec-drawing-delivery-workflow"></a>

## 2 AEC drawing delivery workflow

After exporting a PDF from CAD or BIM, check the title-block data, file names, and page order before sending the set to discipline reviewers. Incorporate review comments in the source drawings, export a new PDF, and compare revisions. Issue the approved revision and archive it with the review and distribution records.

![Illustrated drawing workflow from export and preparation through review, revision, comparison, issue, and archiving.](docs/assets/lypdf-aec-workflow.en.svg)

<a name="title-block-recognition-and-drawing-set-navigation"></a>
<a name="title-block-recognition-and-page-navigation"></a>
<a name="21-title-block-recognition-and-page-navigation"></a>

### 2.1 Title-block recognition and drawing set navigation

<a name="define-title-block-templates-and-match-sheet-formats"></a>

#### 2.1.1 Define title-block templates and match sheet formats

In **Title-block template definition**, create a scheme with field regions for drawing number, title, revision, and discipline for each sheet format. For a mixed set, select the scheme in **Export drawing set index**, run **Check paper / match templates**, and inspect unmatched pages in the preview.

<a name="read-title-block-information"></a>

#### 2.1.2 Read title block information

After matching formats, choose **Read title block information** to collect fields from the set. The workflow supports multithreaded reading. Rerun it after changing the selected template or reading orientation. Use the page preview to check missing or uncertain results and correct them in the table.

![A fictional title block with marked regions for drawing number, title, revision, and discipline and examples of generated metadata.](docs/assets/lypdf-guide-title-block.en.svg)

<a name="create-bookmarks-and-page-labels"></a>

#### 2.1.3 Create bookmarks and page labels

Select the reviewed pages and choose **Generate Bookmarks** or **Generate page labels**. Set the fields, their order, and the separator. A bookmark such as “drawing number · title” gives reviewers a direct jump to the drawing. A drawing number also works well as a thumbnail page label or as a file name when splitting the set.

<a name="export-the-drawing-set-index"></a>

#### 2.1.4 Export the drawing set index

Choose **Export CSV** to write the reviewed fields to a spreadsheet-compatible file. Use the index to issue a drawing list, check for missing sheets, or compare delivery sets. Before issuing, compare the CSV with the final PDF page order and revision marks.

<a name="rename-single-page-drawings"></a>

### 2.2 Rename single-page drawings

1. **Check formats and match templates.** Select the folder of single-page PDFs and a title-block scheme, then run **Check paper / match templates**.
2. **Read title block information.** Read the discipline, drawing number, revision, and title in a batch.
3. **Review the results.** Inspect flagged rows against the drawing preview. Change the template, read again, or correct individual fields as needed.
4. **Customize the file name.** In **Filename composition**, arrange the fields and pick a separator. Use `discipline_number_revision_title` or follow your project's naming convention.
5. **Confirm the preview and run.** Choose **Copy and rename in a new folder** or **Rename in place**. The copy option keeps the sources and stops if a destination name already exists.

![A fictional single-sheet renaming example showing format matching, title-block reading, field review, and file-name composition.](docs/assets/lypdf-guide-rename.en.svg)

<a name="prepare-for-issue-and-archive"></a>
<a name="prepare-the-issue-set-and-archive"></a>
<a name="24-prepare-the-issue-set-and-archive"></a>

### 2.3 Prepare for issue and archive

Before issue, check page order, the drawing index, file names, and revisions. Keep the review copy, issued set, and issue log as required by the project so recipients can identify the issued revision.

<a name="stamps-visible-signatures-and-seals"></a>

#### 2.3.1 Stamps, visible signatures, and seals

Choose an existing stamp or import an authorized signature or seal image as a PDF or image stamp. Preview its location on the page, then click to place it. PDF stamps can retain their vector appearance, and image stamps can retain transparency.

For an already signed PDF, open **Certificate signatures** to inspect the signature and its verification results. Use your approved signing workflow for issue sets that require a verifiable certificate signature, and retain the signed original for verification. The stamp tool places the visible signature or seal artwork on the page. [Document editing and original-file protection in Simplified Chinese](docs/adr/0004-document-transactions-and-recovery.md)

<a name="pdf-editing"></a>

## 3 PDF editing

Save a working copy before editing page content, assembling drawings, or adding issue marks. Choose **Edit PDF**, the advanced editing tools, or the page thumbnail menu according to the task.

![A fictional door detail showing how to tint a touched vector object and erase a portion of an auxiliary line.](docs/assets/lypdf-guide-editing.en.svg)

<a name="edit-pdf-mode"></a>

### 3.1 Edit PDF mode

Open **Edit PDF** and filter page objects by text, images, graphics, or groups. Choose paragraph or single-line editing for supported native text, and select another font if needed. Outlined lettering generally appears as graphic objects. OCR can recover the text for reference.

<a name="merge-split-and-organize-pages"></a>
<a name="assemble-the-deliverables"></a>
<a name="242-assemble-the-deliverables"></a>

### 3.2 Merge, split, and organize pages

Add source PDFs, preview the pages, and arrange the order before merging. Split by page or range, and use page labels to name individual output PDFs. From the thumbnail menu, you can also copy pages, insert an external PDF or blank pages, and replace pages. When the source contains certificate signatures, retain the signed original and follow the prompt to prepare a static copy before merging or splitting.

<a name="rotate-individual-pages"></a>

### 3.3 Rotate individual pages

Select the page thumbnail and choose **Rotate page right** or **Rotate page left** to change its orientation in 90° steps. Save the PDF to keep the new orientation. For a temporary reading adjustment, use [Rotate the view](#45-rotate-the-view).

<a name="vector-snapshots"></a>
<a name="references-and-stamps"></a>
<a name="2215-references-and-stamps"></a>

### 3.4 Vector snapshots

Capture a construction detail or part of a plan with **Vector Snapshot**. Press `Ctrl+V` in LYPDF to paste it as a vector markup that can be saved with the review file. Paste into another app to use it as an image. This is useful for placing a reference detail beside a review comment.

![An entry threshold section alongside a vector snapshot and an image markup made from that same detail](docs/assets/lypdf-architect-threshold.en.svg)

<a name="vector-tinting"></a>
<a name="tinting-and-flattening"></a>
<a name="241-tinting-and-flattening"></a>

### 3.5 Vector tinting

<a name="tint-whole-pages"></a>

#### 3.5.1 Tint whole pages

Choose the page range, then apply one color or replace a particular source color. Preview the change and check that fills and fine lines remain distinguishable.

<a name="tint-by-layer"></a>

#### 3.5.2 Tint by layer

In the layers panel, select the unlocked layers you want to tint. For example, highlight the layers associated with a revision while retaining the original colors of the locked layers.

Search the active page by layer name. The query stays in place as you turn pages. Turn off **Current page only** to search the entire document. The Layers toolbar also lets you pick an object to hide, isolate or tint its layer.

<a name="tint-a-region"></a>

#### 3.5.3 Tint a region

**Tint enclosed objects** acts on objects that fall entirely inside the selection. **Tint touched objects** recolors an entire intersecting object, including the parts outside the selection. Pick the command based on how the objects cross the boundary.

<a name="erase-page-content"></a>

### 3.6 Erase page content

Erasing applies to page content within the selected area. Check the boundary before applying it, especially where thin lines touch or cross the area.

<a name="rectangular-erase"></a>

#### 3.6.1 Rectangular erase

Drag a rectangle and release to apply the erasure. Use it for rectangular areas such as a single title-block cell. Press `Esc` before applying to cancel.

<a name="polygonal-erase"></a>

#### 3.6.2 Polygonal erase

Place vertices around the target area. Double-click or press `Enter` to apply, or press `Esc` to cancel. Use the polygon to follow irregular edges and avoid adjoining lines.

<a name="copy-and-paste-in-place"></a>

### 3.7 Copy and paste in place

Copy a markup and press `Ctrl+Shift+V` on a target page to paste at its original page position. Use it to carry review markups between aligned revisions of the same sheet format. Check the placement on the target drawing after pasting.

<a name="add-watermarks"></a>

### 3.8 Add and review watermarks

Add a text or image watermark to the selected pages and set its size, rotation, opacity, and position. You can tile the watermark or place it behind the page content. Preview the result before saving. A short watermark such as “For Review” or “Superseded” can mark a set's intended use.

For files you have permission to edit, open **Document → Watermark → Find and remove watermarks…**. Compare the preview with the original and check individual matches and links. Select a sample to find similar instances or preflight several files before saving new copies. Signed documents stay read-only. Save As PDF keeps the original bytes and signatures.

<a name="add-headers-and-footers"></a>

### 3.9 Add headers and footers

In **Headers and Footers**, select a page range and a position. Enter issue information or insert fields such as `{page}`, `{file}`, and `{date}`. Check the preview for overlap with the drawing border or title block.

<a name="pdf-reading"></a>

## 4 PDF reading

Start in **Fit Page** to locate the part of a large drawing you need, then zoom in. Use tabs, thumbnails, bookmarks, and the layers panel to find the relevant sheets and discipline content.

Compare two files or two pages of the same PDF in linked panes, a lens or an overlay. Pick two matching points per sheet to align the drawings. Select **Edit A** or **Edit B** to choose where new markups go. Save each document separately.

![Reading layouts showing single-page navigation, a two-page spread, and continuous reading.](docs/assets/lypdf-guide-reading.en.svg)

<a name="selection-and-hand-tools"></a>

### 4.1 Selection and hand tools

Use the selection pointer to select native text or click a markup. With the hand tool, drag to pan the drawing, which is useful after zooming in. You can also click a markup with the hand tool.

<a name="single-page-and-two-page-views"></a>

### 4.2 Single-page and two-page views

Use **Single Page** to focus on one drawing, or **Two Pages** to see adjacent pages in the same PDF. A site plan and the index immediately after it can be viewed side by side.

<a name="continuous-reading"></a>

### 4.3 Continuous reading

Continuous reading stacks consecutive pages vertically. The mouse wheel zooms, and `Ctrl` plus the wheel scrolls vertically. Select a thumbnail to jump directly to a sheet.

<a name="fit-page-fit-width-and-zoom"></a>

### 4.4 Fit Page, Fit Width, and zoom

Choose **Fit Page** to see the whole drawing, **Fit Width** to fill the reading area horizontally, or set the zoom level for closer inspection. Use the calibrated scale in [Engineering measurement](#6-engineering-measurement) to determine drawing dimensions.

<a name="rotate-the-view"></a>

### 4.5 Rotate the view

Rotate the view to make a sideways drawing or title block easier to read. This changes the on-screen view and leaves the saved page orientation as set in the document. To persist a rotation, use [Rotate individual pages](#33-rotate-individual-pages) from the thumbnail menu.

<a name="find-text"></a>

### 4.6 Find text

Search for a drawing number, equipment tag, or keyword to find its page and location. Search relies on text available in the PDF. Use OCR on a relevant page or region when you need to read scanned or outlined lettering.

<a name="ignore-line-weights"></a>

### 4.7 Ignore line weights

Show page strokes as fine lines to see crowded linework, endpoints, and intersections more clearly. Saving preserves the original stroke weights. Fills, text, images, and markups retain their normal display.

<a name="drawing-grid"></a>

### 4.8 Drawing grid

<a name="show-the-grid"></a>

#### 4.8.1 Show the grid

Press `F7` to show a drawing grid for paper-space positioning. The visible grid becomes less dense when you zoom out.

<a name="snap-to-the-grid"></a>

#### 4.8.2 Snap to the grid

Press `F9` to snap to grid intersections in operations that support snapping. Page-content snaps take priority. Grid display and snapping can be toggled independently.

<a name="set-the-grid-spacing"></a>

#### 4.8.3 Set the grid spacing

Right-click the grid toggle or open the drawing grid settings. Enter the spacing in paper millimetres. The grid starts at the top left of the page, and snapping uses the configured spacing.

<a name="drawing-review"></a>
<a name="review-drawings"></a>
<a name="22-review-drawings"></a>

## 5 Drawing review

Use markups to record the location, issue, and response directly on a sheet. The examples use door, flooring, and room details from an original community reading room plan.

<a name="markup-toolbox"></a>
<a name="drawing-markups"></a>
<a name="221-drawing-markups"></a>

### 5.1 Markup toolbox

Choose a tool in the Markup menu or toolbar. Select a markup to adjust its appearance in the properties pane or edit supported shapes using their handles.

<a name="lines-circular-arcs-elliptical-arcs-and-freehand-pen"></a>
<a name="lines-and-curves"></a>
<a name="2214-lines-and-curves"></a>

#### 5.1.1 Lines, circular arcs, elliptical arcs, and freehand pen

Use lines and arrows to indicate direction, circular arcs to trace curved walls, and elliptical arcs to follow arched window heads. Use the freehand pen for quick sketches and hand-drawn marks.

<a name="polylines"></a>

#### 5.1.2 Polylines

Plot a corridor route or trace a boundary one vertex at a time. After drawing, you can add or remove nodes, convert supported segments to curves, and choose line endings.

![Six architectural details show a line arrow, a polyline, a labeled line, a circular arc, an elliptical arc, and a filled sector.](docs/assets/lypdf-architect-circulation.en.svg)

<a name="rectangles-polygons-and-sectors"></a>

#### 5.1.3 Rectangles, polygons, and sectors

Click one corner of the rectangle, move the pointer to preview it, then click the opposite corner. Rectangles and polygons start with fine 45° hatching on a transparent background. Trace an irregular boundary with a polygon, draw a filled sector to show a door swing, or circle a detail with an ellipse.

<a name="revision-clouds"></a>

#### 5.1.4 Revision clouds

Draw a revision cloud around the current change. Place points and press `Enter` to close the cloud, or hold `Ctrl` while dragging to draw a rectangular cloud. Adjust the cloud intensity while keeping the drawing visible inside its boundary.

<a name="text-line-patterns"></a>

#### 5.1.5 Text line patterns

Repeat custom text along a line or polyline to identify a discipline boundary, the limits of a review, or a service route. Set the label spacing and adjust the pattern and width of the connecting line. The test notes list the line patterns and conditions checked in another PDF viewer. [Text line compatibility tests in Chinese](docs/development/sarasa-text-line-compatibility.md)

<a name="text-boxes"></a>

#### 5.1.6 Text boxes

Place a comment in a clear area of the drawing. Set the font, size, text color, outline, background, and horizontal or vertical alignment. Double-click a text box to edit its contents.

<a name="underline-strikeout-squiggly-underline-and-highlight"></a>
<a name="text-review"></a>
<a name="2212-text-review"></a>

#### 5.1.7 Underline, strikeout, squiggly underline, and highlight

Select PDF text and underline it for review, strike it out to propose deletion, add a squiggly underline for a question, or highlight it for emphasis. The markup follows the selected text's direction, which is useful in schedules and design notes.

![Four text markups on the A-601 door schedule distinguish deletions, review items, and emphasis.](docs/assets/lypdf-architect-door-schedule.en.svg)

<a name="text-callouts-and-cloud-callouts"></a>
<a name="revision-clouds-and-notes"></a>
<a name="2211-revision-clouds-and-notes"></a>

#### 5.1.8 Text callouts and cloud callouts

Use a text callout to point to a door threshold or other precise location, or a cloud callout to attach a note to a larger revision area. When you reposition the text box, the arrow target or cloud stays in place.

![A cloud callout surrounds the D-02 door and swing, while an arrow points to the joint at the D-01 threshold.](docs/assets/lypdf-architect-plan-review.en.svg)

<a name="line-styles-and-hatch-patterns"></a>
<a name="shapes-and-fills"></a>
<a name="2213-shapes-and-fills"></a>

#### 5.1.9 Line styles and hatch patterns

Use the properties pane to adjust line width, dash style, and color. Shapes such as rectangles, ellipses, and polygons can use solid fills or patterns such as hatching, grids, brick, and dots. Adjust applicable pattern colors, scales, and fill opacity to distinguish finishes, mats, and areas needing rework. Tests with Bluebeam Revu 20 covered display and round-trip editing of 11 standard hatch patterns. [Release test notes in Chinese](docs/releases/1.0.0-beta.2.md)

Select a supported PDF shape created in Bluebeam Revu to view or change its fill **Highlight** setting. Turning it off restores normal fill behavior. For symbols placed from the drafting toolbox, change the symbol color and text color independently in Properties.

![On A-102, a rectangle encloses the threshold and a hatched polygon traces the entrance mat.](docs/assets/lypdf-architect-floor-finishes.en.svg)

<a name="format-painter"></a>

#### 5.1.10 Format painter

Use the eyedropper to pick up the appearance of one markup, then click another to apply the compatible properties. For example, use the same outline and fill on all markups for a particular finish. Press `Esc` to exit the tool.

<a name="flatten-markups"></a>

#### 5.1.11 Flatten markups

In the Markup menu, choose the current page, the current document, or a custom list of PDFs. Filter by markup type and author, then check the preview before applying. You can also right-click selected markups to flatten them. The current page and document commands save to the original file by default. Choose a copy to keep the original editable. Batch jobs write complete copies and flatten only the requested pages.

LYPDF writes supported markups to the `LY-Marks` layer as page content. Flattening leaves SHX comments intact. Use the separate drawing tools to convert them to hidden text or remove them.

<a name="markup-management"></a>
<a name="222-markup-management"></a>

### 5.2 Markup management

<a name="markup-list-filters-and-sorting"></a>

#### 5.2.1 Markup list, filters, and sorting

Use the Markup List at the bottom of the window to search by keyword, filter entries, or sort by column. Select an entry to locate its markup on the drawing. This is useful when several disciplines review the same sheet.

Use **Issue and replies** to keep dated, attributed review comments with each markup. To copy them to a revised set, open both PDFs and choose **Migrate annotations** in the destination. Preview page pairs by page number, drawing number or custom mapping before copying.

<a name="markup-properties-authors-and-replies"></a>

#### 5.2.2 Markup properties, authors, and replies

Select a markup to view or change its available properties. The list shows the type, author, creation time, and page. Open a note and add or remove replies to keep responses with the original markup. The author name is configurable in Settings.

<a name="groups-alignment-and-stacking-order"></a>

#### 5.2.3 Groups, alignment, and stacking order

Use a marquee or lasso to select markups. Group the items that describe one issue, and lock or reorder applicable objects. For example, move a filled shape behind a note to keep the text readable.

<a name="alignment-and-distribution-tools"></a>

### 5.3 Alignment and distribution tools

On the same page, select at least two markups or groups to align their edges or centers. Select at least three to distribute them horizontally or vertically with equal gaps. Use these tools to align note boxes or space a series of callouts.

<a name="engineering-measurement"></a>
<a name="measuring-drawings"></a>
<a name="2216-measuring-drawings"></a>

## 6 Engineering measurement

<a name="scale-units-and-precision"></a>

### 6.1 Scale, units, and precision

<a name="global-scale-per-page-scale-and-calibration"></a>

#### 6.1.1 Global scale, per-page scale, and calibration

Set a known `1:n` ratio in Measurement Settings. When sheets in the same PDF use different scales, enable per-page settings and calibrate the current sheet using two endpoints and their known distance. Confirm the scale against a dimension on the drawing before taking measurements.

<a name="metric-and-imperial-units-precision-and-length-rounding"></a>

#### 6.1.2 Metric and imperial units, precision, and length rounding

Choose metric or imperial units and set display precision separately for lengths and areas. Lengths can be rounded to the nearest `1`, `5`, or `10 mm` before display in the chosen units. The original measured value is retained.

<a name="length-perimeter-area-and-angle"></a>

### 6.2 Length, perimeter, area, and angle

<a name="straight-line-length-and-horizontal-or-vertical-projection"></a>

#### 6.2.1 Straight-line length and horizontal or vertical projection

Measure the straight-line distance between two points or take only the horizontal or vertical projection. Use these tools to verify a clear doorway width, a span in plan, or a height in elevation.

<a name="polyline-length-and-closed-perimeter"></a>

#### 6.2.2 Polyline length and closed perimeter

Follow successive points to measure the total length of a corridor or service route. Use the perimeter tool to check the length around an enclosed space.

<a name="polygon-area-and-three-point-angle"></a>

#### 6.2.3 Polygon area and three-point angle

Trace a room or paved area to measure its polygon area. To measure an angle, pick a point on each side with the shared vertex as the second point. Measurements can be saved as editable markups.

![On A-104, dimensions from the internal wall faces show the seminar room's net size, perimeter, and area. Polyline length and three-point angle appear alongside.](docs/assets/lypdf-architect-room-measurements.en.svg)

*The example room measures 3415 × 3415 mm internally, with an area of 11.66 m² and a perimeter of 13.66 m.*

<a name="measurement-properties-and-categorized-takeoff"></a>

### 6.3 Measurement properties and categorized takeoff

<a name="names-categories-and-units"></a>

#### 6.3.1 Names, categories, and units

In the properties pane, assign a name, category, and unit to a measurement, such as “Seminar room floor / Flooring / m².” The Markup List supports filtering by measurement type, category, and unit and searching by name. You can edit the category and unit in the list.

<a name="filtering-and-totaling-measurements-in-the-same-units"></a>

#### 6.3.2 Filtering and totaling measurements in the same units

Filter the list to “Flooring” and `m²`, locate each measurement on the drawing, verify its boundary, and record the values in a takeoff table. For example, `11.66 m²` for the seminar room and `3.24 m²` for the entry give `14.90 m²` in total. Record doorway clear widths and wall lengths separately by purpose and unit.

<a name="snapping"></a>

## 7 Snapping

Enable **page-content snapping** while drawing or measuring to pick intersections, endpoints, midpoints, and positions along vector segments. Snap settings let you adjust sensitivity. When targets lie close to one another, use the status bar to confirm which target was picked.

With **markup control points** enabled, you can also snap to endpoints, vertices, frame handles, and the four quadrant points on an ellipse. Grid snap places geometry at regular intervals and has its own setting.

![Three snap examples distinguish a PDF vector endpoint, an existing markup control point, and a grid intersection.](docs/assets/lypdf-guide-snapping.en.svg)

<a name="drawing-comparison"></a>
<a name="compare-revisions-and-re-review"></a>
<a name="23-compare-revisions-and-re-review"></a>

## 8 Drawing comparison

<a name="compare-two-pdf-pages"></a>
<a name="compare-pdf-pages"></a>
<a name="231-compare-pdf-pages"></a>

### 8.1 Compare two PDF pages

Use **Document → Compare PDF Pages** to overlay two revisions of the same sheet. Use the overlay during re-review to check changes to openings, walls, service routes, or annotations.

<a name="select-and-align-pages"></a>

#### 8.1.1 Select and align pages

Set the previous issue as **A · Baseline** and the revised issue as **B · Comparison**. Either side can use an open document or an external PDF. Use the drawing number to find each page, then choose the alignment.

| Alignment | Use it when |
| --- | --- |
| Center · Physical 1:1 | The sheets use the same scale and share a page center. |
| Fit B to A proportionally | The same drawing was published on different paper sizes. |
| Top left · Physical 1:1 | Both sheets use the same top-left reference. |

<a name="blend-modes-and-color-presets"></a>

#### 8.1.2 Blend modes and color presets

Check fixed references such as sheet borders or grids before reading differences. Color A identifies content unique to the baseline, color B identifies content unique to the revised sheet, and their blend indicates overlap. Select a preset or adjust the colors separately.

| Blend mode | Overlap | Presets (A / B) |
| --- | --- | --- |
| Multiply | Darker | Light blue / light orange, light red / light green, light violet / yellow-green |
| Screen | Lighter | Deep blue / ochre, burgundy / deep green, deep violet / olive green |

![Door D-02 in the baseline, revised plan, and Multiply overlay](docs/assets/lypdf-architect-door-comparison.en.svg)

*In this original example, the opening moves 510 mm along the partition. Its width and swing direction stay the same. Violet shows the previous position and yellow-green shows the new one.*

<a name="review-differences-and-export"></a>

#### 8.1.3 Review differences and export

Use a difference threshold of `0 mm` to show every detected difference. Raise it if minor output precision differences produce doubled edges, and return to `0 mm` to inspect fine changes. Raster PDF export uses the selected DPI and reflects the displayed threshold. Vector PDF export retains supported vector objects and the selected page alignment. The pixel threshold applies to the preview and raster output. For a dense sheet whose recipients only need to review it, use the raster option.

<a name="hyperlinks"></a>

## 9 Hyperlinks

<a name="link-annotations"></a>

### 9.1 Link annotations

<a name="detail-references-and-document-links"></a>

#### 9.1.1 Detail references and document links

With **New Link**, draw the clickable region around a detail reference and specify a destination page in the PDF. For example, link `4/A-501` on the plan to the threshold section. After assembling or reordering sheets, open the output and test the important references. [Door threshold reference example](#revision-clouds-and-notes)

<a name="web-links-and-link-management"></a>

#### 9.1.2 Web links and link management

A link can also point to a web address. **Manage Links** lists links on the current page or throughout the document. Use it to locate links, open destinations, edit supported links, redraw clickable regions, or delete selected link annotations in batches. The list is also useful for checking destinations before issue.

<a name="format-conversion"></a>

## 10 Format conversion

<a name="export-and-conversion"></a>

### 10.1 Export and conversion

Choose an output in the **File** menu according to how the result will be used. Return drawing geometry to CAD, render sheet images for another document, or preserve sheet sizes in an image-only PDF for review.

![An engineering PDF exported as DWG or DXF, page images, and an image-only PDF](docs/assets/lypdf-guide-conversion.en.svg)

<a name="export-dwg-and-dxf"></a>

#### 10.1.1 Export DWG and DXF

In **Export CAD (DWG/DXF)**, choose the pages and scale. The output retains extractable paths, usable text, and mappable layers where possible. Outlined lettering can export as vector paths. Sheets are laid out by their borders in one millimeter-based model space. Use scale `1` for paper-size output, then verify a known dimension before using the geometry. Review the conversion report and deliver referenced image assets alongside the CAD file and report. [CAD export notes](docs/adr/0006-cad-export-worker.md)

<a name="export-page-images"></a>

#### 10.1.2 Export page images

Select pages, DPI, and PNG, JPG, BMP, or TIF in the image export dialog. Produce a single image, separate page files, or a vertical strip. The render uses the specified resolution directly. Choose DPI for the intended view size when the output needs to show fine lettering.

<a name="create-an-image-only-pdf"></a>

#### 10.1.3 Create an image-only PDF

Render selected pages into a new PDF at the selected DPI. Physical page sizes and the visible appearance of markups carry through. The new pages consist of images. For later text searches, navigation by bookmarks, or signature verification, use the corresponding original PDF.

<a name="local-batch-processing-and-mcp"></a>
<a name="3-local-batch-processing-and-mcp"></a>

## 11 Local batch processing and MCP

<a name="connect-to-a-worker-or-an-open-window"></a>

### 11.1 Connect to a worker or an open window

An agent on the Windows PC can use local stdio to call authorized LYPDF tools. Worker mode handles files in approved folders. Window mode works with a selected desktop session. The user grants read and output access separately. The agent client and its service settings govern their handling of returned text and previews. [MCP guide in Simplified Chinese](docs/mcp/LYPDF-MCP使用说明书.md) · [Privacy notice](licenses/PRIVACY-NOTICE.md)

<a name="read-title-blocks-in-batches-and-rename-drawing-copies"></a>

### 11.2 Read title blocks in batches and rename drawing copies

Specify a folder and select one of your locally saved title-block schemes. Check the matched sheet sizes, reading orientations, and proposed names before committing. MCP copies the single-sheet PDFs to an authorized output folder and leaves the originals at their original paths. [2.2 Desktop renaming workflow](#rename-single-page-drawings)

<a name="themes-and-icon-styles"></a>
<a name="4-themes-and-icon-styles"></a>

## 12 Themes and icon styles

<a name="three-themes-on-windows-11"></a>
<a name="windows-11-screenshots"></a>
<a name="41-windows-11-screenshots"></a>

### 12.1 Three themes on Windows 11

Use **File → Settings → Appearance and Fonts** or the **Theme** control in the title bar. Light uses dark text on light surfaces, Dark reverses the palette, and Cool Gray uses blue-gray surfaces with a pale blue focus indicator. **System** follows the Windows light or dark setting. The Windows 11 screenshots show the same sample drawing at the same window size. Select an image to open the full-size view.

| Light | Dark | Cool Gray |
| :---: | :---: | :---: |
| [<img src="docs/assets/screenshots/lypdf-review-light.en.png" width="240" alt="LYPDF drawing view in the Light theme">](docs/assets/screenshots/lypdf-review-light.en.png) | [<img src="docs/assets/screenshots/lypdf-review-dark.en.png" width="240" alt="LYPDF drawing view in the Dark theme">](docs/assets/screenshots/lypdf-review-dark.en.png) | [<img src="docs/assets/screenshots/lypdf-review-cool-gray.en.png" width="240" alt="LYPDF drawing view in the Cool Gray theme">](docs/assets/screenshots/lypdf-review-cool-gray.en.png) |

<a name="app-and-pdf-file-icons"></a>
<a name="icon-schemes"></a>
<a name="42-icon-schemes"></a>

### 12.2 App and PDF file icons

Preview the app and PDF file icons in **Icon Scheme**. Violet is the default. Coral, Ice Blue, and Green are available as alternatives. Saving applies the scheme to the LYPDF window and PDF file icons associated with LYPDF.

|  | Violet (default) | Coral | Ice Blue | Green |
| --- | :---: | :---: | :---: | :---: |
| App icon | <img src="Resources/IconLibrary/schemes/violet/app-preview.png" width="54" height="54" alt="Violet app icon"> | <img src="Resources/IconLibrary/schemes/coral/app-preview.png" width="54" height="54" alt="Coral app icon"> | <img src="Resources/IconLibrary/schemes/ice-blue/app-preview.png" width="54" height="54" alt="Ice Blue app icon"> | <img src="Resources/IconLibrary/schemes/green/app-preview.png" width="54" height="54" alt="Green app icon"> |
| PDF file icon | <img src="Resources/IconLibrary/schemes/violet/pdf-preview.png" width="54" height="54" alt="Violet PDF file icon"> | <img src="Resources/IconLibrary/schemes/coral/pdf-preview.png" width="54" height="54" alt="Coral PDF file icon"> | <img src="Resources/IconLibrary/schemes/ice-blue/pdf-preview.png" width="54" height="54" alt="Ice Blue PDF file icon"> | <img src="Resources/IconLibrary/schemes/green/pdf-preview.png" width="54" height="54" alt="Green PDF file icon"> |

<a name="installation-and-updates"></a>
<a name="5-installation-and-updates"></a>

## 13 Installation and updates

<a name="supported-platforms-and-setup"></a>

### 13.1 Supported platforms and setup

| Platform | Beta coverage |
| --- | --- |
| Windows 11 x64 | Verified installation, upgrade, launch, PDF opening, and uninstallation. |
| Windows 10 22H2 x64 | User compatibility testing. Validate the installer on the intended PC. |

The public release page provides the Windows x64 installer, corresponding source archive, and `SHA256SUMS.txt`. Save your work and close LYPDF before running setup. You can choose the installation folder. Setup checks the Microsoft Visual C++ x64 runtime and Windows App Runtime 1.8 and downloads missing runtimes from Microsoft. Setup can run offline when both are present. [Beta downloads](https://github.com/lingyu521/LYPDF/releases/tag/v1.0.0-beta.13)

<a name="check-for-updates"></a>

### 13.2 Check for updates

Starting with beta.3 build 1797172189486, open **Help → Check for updates** to check for releases anonymously. Automatic checks at startup are off by default. You choose when to open the release page and download an update.

Choose **Stable and beta** to receive beta.13 and future beta notifications. **Stable only** skips all betas, including those marked Latest on GitHub. Switching runs a fresh check and saves your choice.

If an older build asks for a token, download the new installer directly from [GitHub Releases](https://github.com/lingyu521/LYPDF/releases). After upgrading, you can remove a previously stored local token in **Check for updates**.

<a name="checks-before-issuing-drawings"></a>
<a name="6-checks-before-issuing-drawings"></a>

## 14 Checks before issuing drawings

<a name="drawing-font-and-viewer-compatibility"></a>

### 14.1 Drawing, font, and viewer compatibility

Review OCR results for drawing numbers and revisions, calibrate before measuring, and inspect scale, text, and layers after CAD export.

LYPDF can display and edit selected PDF markups created in Bluebeam Revu. Tests with Revu 20.2.40.33 covered 11 standard hatches, arcs, selected curve controls, and endpoint editing, saving and reopening of the GAS, HW and 给水 text line styles. Results depend on the markup structure, viewer version and available fonts. [Text line test record in Simplified Chinese](docs/development/sarasa-text-line-compatibility.md) · [Release notes](docs/releases/1.0.0-beta.9.md)

<a name="verify-deliverables-and-retain-originals"></a>

### 14.2 Verify deliverables and retain originals

Open merged, flattened, or exported files in the recipient's software. Check page count, page labels, important links, scale, layers, fonts, and markups the recipient needs to edit. Retain the review set and any certificate-signed originals for verification. Save separate copies for distribution.

<a name="feedback-and-licensing"></a>
<a name="7-feedback-and-licensing"></a>

## 15 Feedback and licensing

<a name="report-an-issue"></a>

### 15.1 Report an issue

Open **Help → About → Report an issue**. Issues and attachments are public. Remove sensitive information first. Include the LYPDF version and build number, Windows version, steps to reproduce, and a sanitized sample you have permission to share. [GitHub Issues](https://github.com/lingyu521/LYPDF/issues)

<a name="software-license-and-third-party-notices"></a>

### 15.2 Software license and third-party notices

Bluebeam and Revu are [trademarks of Bluebeam LLC](https://www.bluebeam.com/legal/intellectual-property/), registered in the U.S. and other countries. LYPDF is an independent project. Compatibility statements cover PDF markup display and editing only and imply no affiliation, certification or endorsement.

The official desktop edition is free for personal, organizational, and commercial use. Original desktop code the rights holder can license is offered under GPL-3.0-only. Distributors of covered binaries must provide corresponding source or a qualifying means of obtaining it under GPLv3. Third-party materials and historical copies retain their respective terms. [GNU GPLv3 text](LICENSE) · [Corresponding source](docs/legal/SOURCE-AVAILABILITY.md) · [Project licensing](docs/legal/PROJECT-LICENSING.md) · [Third-party notices](docs/legal/THIRD-PARTY-NOTICES.md) · [Build instructions](docs/development/publishing.md) · [Architecture decisions](docs/adr/README.md)

Author　王凌宇Lucian
