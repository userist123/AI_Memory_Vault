# Pașii 7-8: encodare, culoare, grading, sunet și muzică

Mutat din `SKILL.md`, secțiunea 3 (bucla de lucru). Numerotarea pașilor rămâne cea din `SKILL.md`.

7. **Encodează și verifică:** `python -I "<S>/finalize.py" "$P/final" "$P/<nume>.mp4"` (`.mov`/`.webm` dacă
   `ALPHA = True`; extensia alege codecul; cu `--loop-check` dacă e
   buclă). fps-ul și numărul de cadre le ia din `events.json`. Codul 1 înseamnă o problemă reală: randare
   neterminată, cadre vechi rămase, fps greșit, porțiuni negre după intrare, imagine înghețată, buclă cu salt. O
   repari, nu o raportezi ca succes. Culoarea: PNG-urile sRGB se convertesc explicit cu matricea BT.709, interval
   limitat (tv), iar cadrele sunt etichetate bt709 cu filtrul `setparams` la capătul lanțului `-vf`, pentru toate
   containerele (.mp4, .webm, .mov): encoderul ia valorile din cadru, iar opțiunile de ieșire `-color_trc` /
   `-color_primaries` singure sunt ignorate la orice encoder (VP9 și ProRes rămâneau `unknown`). Fără asta, ffmpeg folosește BT.601
   și playerele HD arată culori mutate (măsurat 2026-11-26: roșu 224,48,32 devenea 237,63,28). Verifici etichetele:
   `ffprobe -v error -select_streams v:0 -show_entries stream=pix_fmt,color_space,color_transfer,color_primaries,color_range "<fisier>"`.
   H.264 iese `yuv420p` cu `+faststart`; `.webm` cu alfa folosește `yuva420p` și `-auto-alt-ref 0`, iar `.mov` ProRes
   4444 `yuva444p10le`. Limită cunoscută: etichetarea nu convertește curba sRGB în BT.709 (diferență mică, SDR).
   **Grading (opțional, fără re-randare):** `--look warm|cool|teal-orange|cinematic|bw` (subtil, pentru că
   randarea e deja în AgX; negrul rămâne negru, măsurat ≤ 2/255) și/sau `--lut "$P/assets/brand.cube"` (LUT 3D de
   la proprietar, aplicat după look). Merge și cu alfa (`.mov`/`.webm`). Folosești același look la toate
   variantele de format. Look-ul nu repară o randare proastă (metal maro, lumină arsă): aia o repari în scenă.
8. **Sunet** (implicit da, dacă proprietarul nu cere clip mut):
   `python -I "<S>/sound.py" "$P/<nume>.mp4" "$P/events.json" "$P/<nume>_sunet.mp4"` (`--lufs -14` implicit,
   pentru Reels/YouTube/TikTok). Straturile sunt sintetizate (dronă, whoosh, impact, shimmer la fiecare sweep,
   tick la subtitlu), fără sample-uri, deci fără licențe. Refuză un `events.json` care nu se potrivește cu
   video-ul. Fără momente (three.js, scenă proprie) pune doar drona. Țintă -14 LUFS integrat, vârf adevărat
   -1,5 dBTP; sub ~3 s de clip, `loudnorm` nu are destul semnal și iese sub țintă (testat: clip de 2 s = -16,7 LUFS,
   de 5 s = -14,1), deci citești LUFS-ul raportat. Practica (neverificată în documentații oficiale Meta/TikTok):
   YouTube coboară sunetul peste -14 LUFS și nu îl ridică; TikTok e în mare parte nenormalizat. Raportează LUFS-ul și scrie
   `<nume>_sunet_viz.png`, cu forma de undă fără dronă și linii la evenimente (cyan intro, roșu impact, galben
   sweep, alb subtitlu). O citești: whoosh-ul trebuie să crească până la linia roșie. Spui că sunetul n-a fost
   ascultat.
   **Cu muzica proprietarului** (în locul sunetului sintetizat), bătaia aleasă cade exact pe impact, fără
   re-randare: `python -I "<S>/music.py" "$P/<nume>.mp4" "$P/events.json" "$P/assets/piesa.mp3" "$P/<nume>_muzica.mp4"`.
   - `--pick drop` (implicit): intrarea refrenului, adică bătaia după care piesa devine brusc mai puternică.
   - `--pick strong`: cea mai puternică bătaie.
   - `--pick first`: prima bătaie clară.
   - `--at sweep`: alt moment din `events.json`.
   - `--sfx`: pune dedesubt whoosh-ul și impactul sintetizate.
   Raportează BPM-ul și secunda din piesă de la care pornește. Scrie `<nume>_muzica_beats.png`: linia roșie
   (impactul) trebuie să cadă pe începutul unei lovituri mari. Muzica o dă proprietarul (sau are licență), iar
   sursa o notezi în `brief.md`. Nu descarci muzică de pe net.
