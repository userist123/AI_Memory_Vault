# Surse și măsurători datate

Mutat din `SKILL.md`: surse citite și măsurători cu dată (2026-11-26).

- Blender 5.2 LTS, linia de comandă: https://docs.blender.org/manual/en/5.2/advanced/command_line/arguments.html
  (`--python-exit-code`, `-P`, `--` pentru argumente proprii) și randare: https://docs.blender.org/manual/en/latest/advanced/command_line/render.html
  (`-b`, `-o`, `-f`, `-a`, `-E`, `-s/-e`). Manualul „latest” e acum 5.3; versiunea instalată e 5.2.2 LTS (Python 3.13.13
  intern, verificat cu `bpy.app.version_string`), deci folosești adresele `/5.2/`.
- ffmpeg, filtrul `scale` (`in_range`, `out_range`, `out_color_matrix`): https://ffmpeg.org/ffmpeg-filters.html
- Verificate pe acest PC (ffmpeg 9.0.2): matricea BT.601 implicită schimbă culorile, etichetele VUI trebuie scrise cu
  filtrul `setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv` pe cadre (plus
  `-x264-params colorprim=bt709:transfer=bt709:colormatrix=bt709` la H.264); opțiunea de ieșire `-color_trc` singură e
  ignorată de orice encoder (H.264, VP9, ProRes), fiindcă encoderul ia valorile din cadru.
- YouTube Shorts (3 minute): https://support.google.com/youtube/answer/15424877. Specificațiile Reels/TikTok, zonele sigure
  și țintele de volum vin din surse secundare (cercetare Codex + Gemini, 2026-11-26): NEVERIFICATE în pagini oficiale.
- trac.ffmpeg.org (ghidurile H.264/VP9) a refuzat citirea automată (Anubis, 2026-11-26): `-auto-alt-ref 0` pentru
  alfa VP9 e confirmat de rularea locală (`alpha_mode=1` în ffprobe), nu de pagina wiki.
