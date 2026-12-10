# Foam and bubbles: offline look prototypes (M8)

numpy pictures of the foam and bubble look planned in
[docs/milestones/m8-foam-bubbles.md](../../docs/milestones/m8-foam-bubbles.md), used to settle the look against
reference photos before any shader work. They need Python 3 with numpy (`py -m pip install numpy`). Run them from
anywhere; each writes a PNG next to itself (about 40 s each).

| Script | What it does |
|---|---|
| `foam_look.py` | Six panels: the M8 step 1 Rich foam and the planned lace on a fresh foam field, the lace aged, both seen from below, dense whitewater with a low sun. Holds the lace (two layers of rounded polygonal holes, exact Voronoi borders), its height, the foam lighting and the milky water under fresh foam. |
| `bubble_plume.py` | A character plunging in, seen from the side under water at four times: the bubble volume's step (rise, spread, dissolve, emitters), a ray march with clump noise, and sparkles. |

The scripts show the look, not the cost. When a constant changes in game, change it here too.
