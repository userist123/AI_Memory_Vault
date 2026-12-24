# Parametrii scenei și modurile speciale

Mutat din `SKILL.md` (progressive disclosure). Citește înainte de a edita `scena.py`.

### Parametrii (sus în secțiunea SCENA din `scena.py`)

| Parametru | Ce face |
|---|---|
| `MODE` | `reveal` (implicit): titlul sau logo-ul intră și se așază. `turntable`: produsul (sau textul/logo-ul) se rotește în **buclă perfectă**, cameră fixă, fără intrare (vezi `references/moduri.md`). `lowerthird`: plăcuță 3D cu nume (`TEXT`) și funcție (`SUBTITLE`) în stânga-jos, **mereu pe fundal transparent** (encodezi `.mov`/`.webm`); culoarea barei de accent vine din `COLOR` sau `BG_COLOR`, iar plăcuța se adaptează la lungimea numelui. Cu `OUTRO = "exit"` pleacă la final. `endscreen`: ecran de final YouTube (`SECONDS` 5-20): `TEXT` sus, 2 rame 16:9 pentru videoclipuri recomandate și un cerc pentru butonul de abonare, care se desenează singure. Camera e **fixă**; `ANIM3D_ENDSCREEN` tipărește pozițiile în pixeli, pe care le aliniezi în editorul YouTube. `mockup`: captura clientului pe un telefon sau laptop 3D (vezi `references/moduri.md`). `exploded`: piesele unui model se desfac și se reasamblează. `stats`: cifre-cheie care numără, infografic (vezi `references/moduri.md`) |
| `REVEAL` | stilul intrării: `rise` (se ridică din podea, basculând), `drop` (cade de sus în cascadă și sare puțin), `flip` (se întoarce ca o carte; bun pentru logo), `pop` (apare din nimic cu recul) |
| `ALPHA` | `True` = fundal transparent pentru overlay în editoare (Premiere, DaVinci, CapCut). Podeaua devine holdout, fără ceață și halo. Encodezi în `.mov` (ProRes 4444) sau `.webm` (VP9 cu alfa); `.mp4` e respins |
| `DUST` | particule bokeh în aer; `False` pentru un overlay curat sau un look minimalist |
| `OUTRO` | `none` (titlul ține până la final), `exit` (literele pleacă decalat în sus, accelerând), `fade` (se stinge în negru; la `ALPHA` devine `exit`). Ieșirea ocupă ultimele 0,7 s, deci adaugi 0,7 s la `SECONDS` |
| `SHAKE` | tremur scurt de cameră la impact: `0` fără, `1` discret (implicit), `2` puternic |
| `ASPECT` | `16:9`, `9:16` (Reels/Shorts/TikTok), `1:1`, `4:5`. Preview-ul are automat 1/3 din rezoluție, cu același raport |
| `SECONDS` | durata; minim ~3 s (titlul se așază pe la 2 s), 5 s dacă ai `SUBTITLE`. Sub prag apare `ANIM3D_WARN` |
| `FPS` | 30 implicit. Decalajul literelor e calculat în secunde, deci 60 fps dă același ritm |
| `TEXT` | titlul. În 9:16, și în 1:1 cu text lung, se rupe singur pe 2 rânduri; îl poți rupe și tu cu `"\n"`. Orice lungime e adusă la aceeași mărime, pe care sunt calibrate luminile |
| `SVG` | cale absolută către un logo `.svg`, care înlocuiește textul și intră ca un singur obiect. Un dreptunghi de fundal din SVG devine o placă, deci îl scoți înainte. Culorile de brand se păstrează doar cu `MATERIAL = "svg"` |
| `MATERIAL` | `aur` (implicit), `crom` (benzi de reflexie calculate pe rânduri), `plastic` (lăcuit, culoare din `COLOR`), `neon` (tub pe contur), `sticla` (sticlă clară cu refracție; pune singur fundalul `glow`, pe negru n-ar avea ce refracta), `iridescent` (holografic: curcubeu de-a lungul cuvântului, se schimbă cu unghiul), `svg` (**culorile originale** ale logo-ului SVG, fiecare formă colorată separat, în relief strat peste strat) |
| `COLOR` | culoarea RGBA pentru plastic/neon, ex. `(0.85, 0.05, 0.12, 1)` |
| `SUBTITLE` | rând mic sub titlu, care intră după impact; ține finalul viu la clipuri ≥ 4,5 s |
| `FONT` | `segoe-black` (implicit), `arial-black`, `arial`, `impact`, `segoe`, `bahnschrift`, `georgia` (serif elegant), `trebuchet`, `verdana`, `calibri`. Toate au ȘȚĂÎÂ. Altă cale `.ttf` merge doar după verificarea de mai jos |
| `BACKGROUND` | `negru` (implicit) sau `glow`: halo colorat difuz în spate, care dă adâncime și culoare de brand |
| `BG_COLOR` | culoarea halo-ului, ex. `(0.15, 0.35, 1.0, 1)` albastru, `(0.6, 0.05, 0.5, 1)` magenta |
| `HDRI_ID` | HDRI de studio Poly Haven (CC0), descărcat automat în `$CLAUDE_WORK/animatie-3d/_assets/` (implicit `E:/claude-work`); fișierul e verificat cu SHA-256 (fail closed: hash diferit = refuz). Prima descărcare a unei chei nepinuite: se acceptă doar dacă dimensiunea și md5 coincid cu cele din API-ul Poly Haven (HTTPS); abia atunci SHA-256 se salvează automat, atomic, în `%USERPROFILE%\.claude\animatie-3d.asset_pins.json` (în afara folderului sincronizat). `scripts/asset_pins.json` (livrat) are prioritate; livrat vs. salvat în conflict = refuz. Trunchiere sau md5 greșit = refuz, nimic scris |
| `CARD_W`, `SWEEP_W`, `STRIPS` | puterea luminilor; `None` = valori calibrate pe material. Le schimbi doar dacă preview-ul o cere |

### Modurile speciale (detalii în `references/moduri.md`, citește secțiunea înainte de editare)

| `MODE` / unealtă | Pentru | Parametri proprii | Durată recomandată |
|---|---|---|---|
| `turntable` | produs (`MODEL` .glb/.obj/.fbx/.stl) sau text/logo pe soclu, în buclă perfectă | `MODEL`, `STUDIO` dark/light, `TURNS`, `TT_FILL`, `BG_EMIT`, `CONTACT_SHADOW` | 4-6 s |
| `mockup` | captura unei aplicații/site pe telefon sau laptop 3D, culori exacte pe ecran | `DEVICE`, `SCREEN`, `SCREEN_FIT`, `SCREEN_GLARE`, `SCREEN_SHINE` | ~4,5 s |
| `exploded` | piesele unui model se desfac și se reasamblează | `MODEL` (cu piese), `EXPLODE_AXIS` radial/z, `EXPLODE`, `EXPLODE_BACK` | 6 s |
| `stats` | 1-4 cifre-cheie care numără (infografic) | `STATS`, `FONT_LABEL` | 5 s |
| `commercial` | **reclamă de produs** (nu text): 5 cadre cu tăieturi, macro, levitație, ingrediente care orbitează, aterizare + packshot | `MODEL` sau `PRODUCT`, `MATERIAL`, `COLOR`, `INGREDIENTS` (sau fructe reale), `LABEL_IMAGE` (logo-ul clientului pe etichetă), `SPLASH`, `CONDENSATION`, `TEXT` | 10 s |
| `particles` | particule care zboară și formează textul/logo-ul, apoi textul solid | `PARTICLES`, `PARTICLE_STYLE`, `PARTICLE_KEEP` | 4 s |
| `kinetic` | 2-5 fraze una după alta (cârlig -> beneficiu -> îndemn), tipografie cinetică 3D | `PHRASES`, `KINETIC_STYLES` | ~2,5 s/frază + 1 s |
| `lowerthird`, `endscreen` | plăcuță cu nume (transparent) / ecran de final YouTube | `TEXT`, `SUBTITLE` (vezi tabelul de mai sus) | 4-6 s / 5-20 s |
| `img2model.py` | din **poză** -> model 3D local (TripoSR), apoi `turntable` | `--tilt`, `--mc-res`, `--no-rembg` | ~10 s/poză |
