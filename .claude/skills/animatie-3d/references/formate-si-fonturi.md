# Toate formatele dintr-o comandă și fonturi noi

Mutat din `SKILL.md` (secțiunea 1).

### Toate formatele dintr-o comandă

`python -I "<S>/variants.py" "$P" --aspects 16:9 9:16 1:1` (cu `run_in_background`; ~4-5 min/format la 1080p).
Pentru fiecare format: subfolder `v_16x9/` etc., randare, `finalize.py`, sunet, contact sheet și 3 cadre la
rezoluție plină. Cu `--preview` faci întâi o probă rapidă a tuturor formatelor (~25 s/format), iar cu
`--ext mov --mute` produci variante transparente. `--look`/`--lut` aplică același grading la toate formatele. Citești `final_sheet.png` din FIECARE subfolder.
Mai face: `scene.blend` per format, verificarea de buclă automată la turntable și cadre noi la fiecare rulare (le
șterge pe cele vechi). E singura excepție de la regula „formatul stă în `scena.py`”: aici `--aspect` vine din
`--aspects`. Fluxul e: preview + probă la rezoluție plină pe formatul din `scena.py` (pașii 3-5), apoi
`variants.py --preview` pentru o privire pe toate formatele, apoi `variants.py` final. Timpul crește cu numărul
de pixeli: 9:16 și 16:9 (2,07 MP) durează ~1,8x cât 1:1 (1,17 MP).

**Font nou (de brand sau din `$ANIM3D_FONTS`, implicit `C:/Windows/Fonts`):** verifici ÎNAINTE de randare că are diacriticele. Multe
fonturi decorative (Gill Sans, Rockwell, Bauhaus, Stencil) n-au ș/ț și Blender le lasă goale:
`ffmpeg -y -f lavfi -i color=black:s=900x110 -vf "drawtext=fontfile='C\:/cale/font.ttf':text='ȘȚĂÎÂ șțăîâ':x=20:y=20:fontsize=60:fontcolor=white" -frames:v 1 "$P/font_check.png"`
Citești PNG-ul: pătrățele sau litere lipsă înseamnă font nepotrivit.
