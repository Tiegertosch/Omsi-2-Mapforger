# Architecture Decision Records (English Translation)

> Full, unabridged English translation of [Documentation/Decisions.md](../Decisions.md) (`ADR 001`–`ADR 108`), split into 19 readable parts.
> Note: `ADR 098` (the UI rework milestone log, ~29,000 words) is split across Parts 11–16.

## Parts

| Part | Scope | Source Lines | Words |
| --- | --- | --- | --- |
| [01](part-01-adr-001-024.md) | ADR 001–024 | 3–248 | 6,955 |
| [02](part-02-adr-025-039.md) | ADR 025–039 | 249–452 | 7,068 |
| [03](part-03-adr-040-045.md) | ADR 040–045 | 453–634 | 6,940 |
| [04](part-04-adr-046-053.md) | ADR 046–053 | 635–821 | 6,916 |
| [05](part-05-adr-054-065.md) | ADR 054–065 | 822–1030 | 6,411 |
| [06](part-06-adr-066-075.md) | ADR 066–075 | 1031–1208 | 5,909 |
| [07](part-07-adr-076-084.md) | ADR 076–084 | 1209–1380 | 5,494 |
| [08](part-08-adr-085.md) | ADR 085 | 1381–1458 | 4,249 |
| [09](part-09-adr-086-092.md) | ADR 086–092 | 1459–1622 | 6,213 |
| [10](part-10-adr-093-097.md) | ADR 093–097 | 1623–1700 | 3,585 |
| [11](part-11-adr-098a-core-to-m3.md) | ADR 098 (Part A: Core through M3) | 1701–1776 | 6,448 |
| [12](part-12-adr-098b-m4-step1-to-step6.md) | ADR 098 (Part B: M4 Steps 1–6) | 1777–1824 | 4,349 |
| [13](part-13-adr-098c-m4-step7-to-m5-step1.md) | ADR 098 (Part C: M4 Step 7 through M5 Step 1) | 1825–1905 | 6,196 |
| [14](part-14-adr-098d-m5-step2-to-m6-step4.md) | ADR 098 (Part D: M5 Step 2 through M6 Step 4) | 1906–1961 | 5,563 |
| [15](part-15-adr-098e-m6-step5-to-m7-step7.md) | ADR 098 (Part E: M6 Step 5 through M7 Step 7) | 1962–1997 | 6,508 |
| [16](part-16-adr-098f-m8.md) | ADR 098 (Part F: M8) | 1998–2017 | 2,867 |
| [17](part-17-adr-099-104.md) | ADR 099–104 | 2018–2242 | 6,844 |
| [18](part-18-adr-105.md) | ADR 105 | 2243–2399 | 8,977 |
| [19](part-19-adr-106-108.md) | ADR 106–108 | 2400–2462 | 1,179 |

## Index of ADRs

### Part 01: [ADR 001–024](part-01-adr-001-024.md)
- ADR 001: Unity 6.6 and URP
- ADR 002: UI Toolkit for the Editor Interface
- ADR 003: Assemblies by Responsibility
- ADR 004: Unity Generates Version-Bound Project Values
- ADR 005: Allowlist for Player Assets Temporarily Removed
- ADR 006: Unity Test Framework as a Direct Dependency
- ADR 007: Measured Tile Edge for `[worldcoordinates]` Maps
- ADR 008: Lossless File Model, Initially Without Writing to Disk
- ADR 009: Working Copy in the Project, Export as a Separate OMSI Map
- ADR 010: AGPL-3.0 and Adoption of `.o3d` Unscrambling from openOMSI
- ADR 011: Undo for Structural Changes via File Snapshots
- ADR 012: Tile Transfers Only Without Tile-Bound References
- ADR 013: Textured Top-Down View via a Camera Beneath the Vector Layer
- ADR 014: Editing in the 3D View with Rotation Rings as a Gimbal
- ADR 015: Interface Following the Corporate Design, Map First
- ADR 016: Object Provenance from Steam File Lists
- ADR 017: New Maps from a Template Map
- ADR 018: Terrain Holes as a Mask, Narrow Profiles as Lines
- ADR 019: `[worldcoordinates]` Tiles Are Web Mercator Tiles
- ADR 020: Chrono Date as a Read-Only View
- ADR 021: Roads Are OMSI Splines
- ADR 022: Fit Terrain to Built Roads, Non-Destructively
- ADR 023: Spline Handles Like MoveIt
- ADR 024: Roads Connect to Junction Objects via Their Splinehelpers

### Part 02: [ADR 025–039](part-02-adr-025-039.md)
- ADR 025: Junctions are inserted into roads, not docked via split splines
- ADR 026: Generated objects are stored under Sceneryobjects\Mapforge in the installation
- ADR 027: Geometry of generated junctions
- ADR 028: Junctions are created where new roads meet existing roads
- ADR 029: Road menu modeled after Cities: Skylines
- ADR 030: Object menu like the road menu, with fixed categories and rendered thumbnails
- ADR 031: Adding and deleting tiles
- ADR 032: New map dialog with all basic settings
- ADR 033: Multiple junctions on a single new road
- ADR 034: Product name OMSI MapWorks
- ADR 035: Rotating arms of generated junctions
- ADR 036: Cleaning up unused generated objects
- ADR 037: Placing rows of objects along roads
- ADR 038: openOMSI as target; maintaining chain offsets and interpreting rows like openOMSI
- ADR 039: Snapping attached objects when placing

### Part 03: [ADR 040–045](part-03-adr-040-045.md)
- ADR 040: Terrain Tools Like openMapper, With a Base Layer for Road Conforming
- ADR 041: Aerial Imagery and Real-World Terrain Heights Like openMapper, Without API Keys
- ADR 042: Editing Chrono Variants, Objects First
- ADR 043: Road Tool Build Modes and Snapping Like Cities: Skylines
- ADR 044: Road Markings on Generated Junctions Like Town Road Lane
- ADR 045: Markings Menu Like the Road Menu

### Part 04: [ADR 046–053](part-04-adr-046-053.md)
- ADR 046: Display AI paths
- ADR 047: Junction right-of-way like "Priorities"
- ADR 048: Connect lanes like the "Lane Connector"
- ADR 049: Build custom road types like "Road Builder"
- ADR 050: Edit path rules and restrict bus lanes
- ADR 051: Dual carriageways — median islands and left-turn lanes
- ADR 052: Edit own maps directly and export into their own folder
- ADR 053: Report bugs via GitHub Issues, including after crashes

### Part 05: [ADR 054–065](part-05-adr-054-065.md)
- ADR 054: Self-Installing Updates from GitHub Releases
- ADR 055: Installer in the Editor's Design
- ADR 056: Program Icon from the Logo
- ADR 057: Reference Index with Per-File Cache
- ADR 058: Open Maps in the Background
- ADR 059: Read Objects Near the Viewport First
- ADR 060: Changing Object Type and Labels in the Base Map and Chrono Variants
- ADR 061: Precise Georeferencing of Classic Maps — Reference Point, Scale, Two-Point Fit, Images Follow Immediately
- ADR 062: Full Aerial Imagery When Zooming — Compressed Copy in the Project, Keeping Textures Longer
- ADR 063: "Satellite and terrain" Window in Four Task-Oriented Tabs
- ADR 064: Editing Rules and Priority in Chrono Variants
- ADR 065: Changing Road Type and Deleting Splines in Chrono Variants

### Part 06: [ADR 066–075](part-06-adr-066-075.md)
- ADR 066: New Roads in Chrono Variants
- ADR 067: Enabling and Disabling Lines in Chrono Variants
- ADR 068: Multilingual UI (i18n)
- ADR 069: Outliers and Water in Real-World Terrain Heights
- ADR 070: Copying and Pasting Objects
- ADR 071: Random Heading When Placing, Pasting, and for the Selection
- ADR 072: Spline Cant and Skew in the Inspector
- ADR 073: No-Overtaking Path Rule; Detail Level Deliberately Not Editable
- ADR 074: Spline Mirroring and Texture Offset in the Inspector
- ADR 075: Changing the First and Last Day of a Chrono Variant Retroactively

### Part 07: [ADR 076–084](part-07-adr-076-084.md)
- ADR 076: Editing Map Settings After Creation
- ADR 077: Redesigned Inspector (Tabs, Groups, Fixed Action Bar)
- ADR 078: Redesigned Project Window (Task-Based Tabs)
- ADR 079: Creating, Renaming, and Deleting Entry Points
- ADR 080: Rows Follow the Slope (Tilt Flag)
- ADR 081: Exporting Tile Terrain as a DirectX Mesh (.x)
- ADR 082: Editing Object Variable Parent (`[varparent]`)
- ADR 083: Terrain Shaping Follows Road Cant (Cross-Slope)
- ADR 084: Selecting Folders for the Object and Road Menus

### Part 08: [ADR 085](part-08-adr-085.md)
- ADR 085: Traffic Signal Programs – Data Model, Reading, and Writing (Milestone 1)

### Part 09: [ADR 086–092](part-09-adr-086-092.md)
- ADR 086: Pedestrian Crossings at Generated Junctions (Step 1: Paths Only)
- ADR 087: Parking Rows Along Roads
- ADR 088: Daily Curves for Traffic and Passengers
- ADR 089: Width and Direction of Paths in Path Mode
- ADR 090: Reading and Rendering Road Profiles Completely (`[path_2]`, Texture Offset, Skew, `[patchwork_chain]`)
- ADR 091: Painting Terrain Textures (Masks, Transitions, New Textures)
- ADR 092: Editing Timetables (Departures, Tours, Travel Times)

### Part 10: [ADR 093–097](part-10-adr-093-097.md)
- ADR 093: New Trips and Lines with Pathfinding; Path Numbers of Profiles with Commented-Out [path]
- ADR 094: Line Tool — Clicking Lines on the Map
- ADR 095: Editing Vehicle Groups and Depots (`ailists.cfg`)
- ADR 096: Completing Timetable Editing — Deleting, Renaming, Stops of Existing Trips, Per-Stop Times
- ADR 097: Tracks (`.ttr`) and Trips with `[station]` for Trains and Trams

### Part 11: [ADR 098 (Part A: Core through M3)](part-11-adr-098a-core-to-m3.md)
- ADR 098: Uncluttered UI – Bottom Bar with Popups, On-Demand Inspector, Right-Click Context Menu

### Part 12: [ADR 098 (Part B: M4 Steps 1–6)](part-12-adr-098b-m4-step1-to-step6.md)
- Continuation of ADR 098 (ADR 098 (Part B: M4 Steps 1–6))

### Part 13: [ADR 098 (Part C: M4 Step 7 through M5 Step 1)](part-13-adr-098c-m4-step7-to-m5-step1.md)
- Continuation of ADR 098 (ADR 098 (Part C: M4 Step 7 through M5 Step 1))

### Part 14: [ADR 098 (Part D: M5 Step 2 through M6 Step 4)](part-14-adr-098d-m5-step2-to-m6-step4.md)
- Continuation of ADR 098 (ADR 098 (Part D: M5 Step 2 through M6 Step 4))

### Part 15: [ADR 098 (Part E: M6 Step 5 through M7 Step 7)](part-15-adr-098e-m6-step5-to-m7-step7.md)
- Continuation of ADR 098 (ADR 098 (Part E: M6 Step 5 through M7 Step 7))

### Part 16: [ADR 098 (Part F: M8)](part-16-adr-098f-m8.md)
- Continuation of ADR 098 (ADR 098 (Part F: M8))

### Part 17: [ADR 099–104](part-17-adr-099-104.md)
- ADR 099: "Traffic rules" tool — setting right-of-way and speed limits with signs (M4, UI rework)
- ADR 100: Named label fields from `.sco` (field schema)
- ADR 101: Road Type window replacing RoadBuilderPanel
- ADR 102: Object list in the bottom bar
- ADR 103: Contour lines (topology) as an overlay on terrain
- ADR 104: Editing individual seasons (`[addseason]` list)

### Part 18: [ADR 105](part-18-adr-105.md)
- ADR 105: Signal Routes (Interlocking Routes)

### Part 19: [ADR 106–108](part-19-adr-106-108.md)
- ADR 106: Native Linux x64 Player
- ADR 107: Tile View Distance Around the Focal Point
- ADR 108: Regional Aerial Imagery, Interchangeable Elevation Sources, and Georeferenced DEMs
