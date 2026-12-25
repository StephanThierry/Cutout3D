# Cutout3D

**Exact-Scale 2D A4 Print + 3D Backing Studio** built on **.NET 10**.

Turn any sheet of printable cutouts (such as Christmas ornaments, stickers, or standees) into:
1. **Matching 3D-printable backings** (`.3mf` for Bambu Studio / OrcaSlicer / PrusaSlicer, plus `.stl` files) with optional top hanging eyelets, glue margin, and top bevel.
2. **An exact-scale A4 PDF** (`210 × 297 mm`) locked 1:1 to the 3D models — complete with a built-in verification ruler and optional X/Y printer calibration so your laser printout and 3D prints match to the sub-millimeter.

---

## Example Input & Generated 3D Output

An example cutout sheet is included in [`examples/christmas_cutouts.png`](examples/christmas_cutouts.png):

<p align="center">
  <img src="examples/christmas_cutouts.png" alt="Example Christmas Cutouts Sheet" width="460" />
</p>

Generated 3D-printable build plate (`.3mf` / `.stl`, default `0.6 mm` thickness, `+0.3 mm` glue margin, top hanging eyelets enabled) produced directly from the image above:

<p align="center">
  <img src="examples/christmas_cutouts_3d_plate.png" alt="Rendered 3D Printable Cutout Backings on Build Plate" width="520" />
</p>

## What the End Result Looks Like

<p align="center">
  <img src="examples/finished_result.jpg" alt="Finished 2D Paper Cutouts Glued onto Matching 3D-Printed Backings with Hanging Eyelets" width="680" />
</p>

When you run a sheet like the example above through **Cutout3D**:

- **From your 3D printer (e.g., Bambu Lab):** You get a build plate of flat, sturdy plastic silhouettes (default **0.6 mm thick**, adjustable from `0.2 mm` to `30 mm`) that **exactly match each cutout's outer dotted-line shape** — oriented face-up (never mirrored) with an optional **`+0.3 mm` glue margin** so the paper never overhangs the edge.
- **Optional hanging eyelets (Phase 2):** Each 3D backing can include a smooth circular hanging loop fused cleanly **outside** the top contour, so you can thread string or ribbon through the ornament without cutting around a loop on the paper.
- **From your A4 color laser printer (e.g., Brother):** You get a crisp A4 PDF containing only the **enabled** cutouts at the **exact same millimeter scale** as the 3D prints, plus a `100 mm` check bar in the bottom margin.
- **Final assembly:** Cut each figure along its dotted line with scissors and glue it flat onto the matching 3D-printed backing (glue stick, PVA, or spray adhesive). The result is a sturdy, crisp, double-layered ornament or decoration with full-color printed artwork and a durable 3D-printed core.

---

## Getting Started

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download)

### Launch & Try in 30 Seconds
```powershell
cd D:\dev\github.com\Cutout3D
dotnet run
```
Open the `http://localhost:...` URL printed in the terminal, then click **🎄 Try Example Sheet** (or drag & drop your own PNG/JPG).

### App Walkthrough

<p align="center">
  <img src="examples/app_walkthrough.png" alt="Cutout3D App Interface Walkthrough" width="880" />
</p>

1. **Interactive A4 Canvas:** Shows your exact A4 sheet (`210 × 297 mm`). Green outlines trace each detected cutout, gray checkerboard squares show transparent / cut-away areas, and blue rings show optional top hanging eyelets. Click any cutout to select it, or drag any blue eyelet directly to reposition it.
2. **Zoom & View Controls:** Use your **scrollwheel** to zoom (`50% – 800%`), **right-click** or **middle-click drag** to pan, and click **`100%`** to reset the view. Toggle **Transparency Grid**, **Outlines**, or **Glue Margin** to verify every contour.
3. **3-Step Workflow Tabs:**
   - **1. Detect:** Adjust **Output Scale (%)** (or set a target height in `mm` for a selected cutout) — 2D PDF and 3D prints stay locked 1:1. Auto-detects dotted-line dash gaps and preserves opaque white padding on transparent PNGs.
   - **2. 3D & Eyelets:** Set 3D backing geometry, build plate size, eyelets, and enable/disable individual cutouts.
   - **3. Calibration:** Optional 150 × 150 mm 2D/3D calibration kit if your laser printer needs X/Y scaling compensation.
4. **3D Thickness & Eyelets:** Configure **3D Thickness** (default `0.6 mm`, range `0.2 – 30 mm`), **Glue Margin** (`+0.3 mm`), **Top Bevel**, and **Hanging Eyelets** (**Enable All**, **Auto-Top All**, **🎯 Click to Place**, or the **▲ ▼ ◀ ▶** nudge pad). Unchecking a cutout excludes it from **both** the 3D export and the A4 PDF.
5. **Export 2D PDF + 3D:**
   - **📄 A4 Print PDF** — Print at **100% / Actual Size** (disable *"Fit to Page"*). Measure the bottom `100 mm` check bar to verify scale.
   - **📦 STLs (ZIP)** — Individual `.stl` per cutout plus `plate_combined.stl`.
   - **🧊 Bambu 3MF** — Multi-object `.3mf` ready to slice in Bambu Studio / OrcaSlicer.

---

## Detailed Workflow & Tips

### 1. Upload & Detect (`1. Detect` tab)
- Drag and drop an image (or try [`examples/christmas_cutouts.png`](examples/christmas_cutouts.png)).
- **Transparent PNGs:** All opaque pixels — including opaque white sticker borders — are preserved automatically.
- **Opaque white-background images with dotted lines:** **Auto-detect dotted-line dash gap** automatically bridges the dashes so the outline traces the outer dotted cut line (works for both multi-cutout sheets and single zoomed-in cutouts).
- **Output Scale (2D & 3D Locked):** Resize the whole sheet (`10% – 300%`), use quick presets (`50%`, `75%`, `Fit A4`, `125%`), or enter a target height in `mm` for the selected cutout. Both the A4 PDF and 3D prints stay locked 1:1 while thickness, glue margin, and eyelet hole sizes remain at exact physical millimeters.

### 2. Configure 3D Geometry & Eyelets (`2. 3D & Eyelets` tab)
- **3D Thickness (mm):** Default `0.6 mm` (adjustable from `0.2 mm` to `30 mm`).
- **Glue Margin (mm):** Default `+0.3 mm` slight outset so paper sits cleanly inside the 3D edge.
- **Top Bevel (mm):** Optional chamfer around the top edge.
- **Bambu Build Plate & Auto-pack:** Pick your build plate size (`325 × 320`, `256 × 256`, `180 × 180`) and auto-pack all enabled parts with configurable spacing.
- **Hanging Eyelets:**
  - Click **Enable All**, **Disable All**, or **Auto-Top All** (automatically snaps eyelets onto peaks, flat tops, and V-notches).
  - Toggle individual cutouts or eyelets in the cutout list. Unchecking a cutout excludes it from **both** the 3D export and the A4 PDF (so you don't waste toner).
  - **Move any eyelet:** Drag the blue ring directly on the canvas, use **🎯 Click to Place**, or fine-tune with the **▲ ▼ ◀ ▶** nudge pad and X/Y inputs.

### 3. Canvas Navigation
- **Scrollwheel:** Smooth zoom (`50% – 800%`) centered on your cursor.
- **Right-click drag** or **Middle-click drag:** Pan around when zoomed in.
- **100% button:** Reset zoom and pan.
- **Transparency Grid:** Displays cut-away / transparent areas as gray squares so you can immediately verify what is included in each 3D cutout.

### 4. Export & Print
- **📄 A4 Print PDF:** Print at **100% / Actual Size** (disable *"Fit to Page"* / *"Shrink to Printable Area"*). Measure the `100 mm` check bar at the bottom margin with a ruler to verify scale.
- **🧊 Bambu 3MF:** Open directly in Bambu Studio / OrcaSlicer — all enabled cutouts load as separate named objects in exact millimeters.
- **📦 STLs (ZIP):** Downloads individual `.stl` files per cutout plus `plate_combined.stl`.

---

## Optional 2D ↔ 3D Calibration (`3. Calibration` tab)

Most PLA prints on a Bambu Lab and 100%-scale prints on a Brother color laser will already match within ~0.2–0.4 mm. If you notice any stretch/shrinkage on the `100 mm` check bar (or want sub-0.2 mm precision):

1. Download and print **`calibration_2d_A4_150mm.pdf`** at **100% / Actual Size**.
2. Optionally print **`calibration_3d_150mm.3mf`** (a quick 2 mm frame) and lay it directly on top of the printed square.
3. Measure the printed X and Y outer dimensions (nominal `150.0 mm`) and enter them in the **3. Calibration** tab.
4. Click **Save Calibration** — saved to `calibration.json` and automatically applied to all future A4 PDF exports.

---

## Tech Stack
- **Backend:** ASP.NET Core (.NET 10 Minimal API)
- **Image Processing:** `SixLabors.ImageSharp` (exact Euclidean distance transform morphological closing + Moore-Neighbor contour tracing + Chaikin/RDP smoothing)
- **2D/3D Geometry:** `Clipper2` (offsetting, eyelet boolean union/difference) + Earcut polygon triangulation + native Binary STL, multi-object 3MF, and pure-C# exact-mm PDF 1.4 generators
- **Frontend:** Zero-build HTML5 Canvas, CSS, and vanilla JavaScript
