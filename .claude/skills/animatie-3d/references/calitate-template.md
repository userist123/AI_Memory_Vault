# Ce face diferența față de un intro amator

Mutat din `SKILL.md`: elementele deja prezente în template și regula de dozaj. Le păstrezi, nu le scoți.

Fără ele, rezultatul arată „corect, dar WordArt”: material plat, lumină egală, fundal gol. Le păstrezi și le
dozezi, nu le scoți:

| Element | Unde | Dacă lipsește |
|---|---|---|
| Reflexii din HDRI de studio, ascuns de cameră | `studio_world(ensure_hdri(...))` | metalul e maro sau plat |
| Banda orizontului întunecată în HDRI | `horizon=(0.3, 0.8)` | podeaua lucioasă iese albă |
| Softbox legat de cameră | `card.parent = cam` | fețele frontale devin olivii când camera orbitează |
| Crom: benzi albă/caldă cu linie închisă, calculate **pe fiecare rând** | `MATERIAL == "crom"` | cromul arată a plastic gri |
| Contur cald/rece și benzi cu **light linking** doar pe litere | `light_linking.receiver_collection` | pete și benzi în podea |
| Lumini fără umbre pe podea; raza luminează doar ceața | `use_shadow=False`, `diffuse/specular_factor=0` | umbre-bloc negre sub text |
| Litere decalate (tot reveal-ul în ~0,6 s) + overshoot + settle | `split_letters()` + `stagger_reveal()` | textul „bloc” trădează generarea automată |
| **Moment de impact**: sweep rapid (~0,6 s) pe litere + puls de bloom + punch-in de zoom 3%; al doilea sweep la clipuri lungi | `impact_pulse()`, cheile lui `Sweep` | impactul se aude, dar nu se vede |
| Bevel lat (0,03) care prinde linii de lumină pe muchii | `text_3d(..., bevel=0.03)` | muchiile nu strălucesc la 1080p |
| 85 mm, DOF f/2.8 pe fața textului, orbită 3/4 → aproape frontal | `fit_camera` + `orbit()` | perspectivă „de cutie” |
| Praf bokeh + raze în ceață limitată la zona din fața textului | `dust()`, `god_rays()` | spațiu steril / „bec” sus în cadru |
| Bloom pe highlight-uri, aberație mică, vignetă, AgX High Contrast, dither | `compositor()` | imagine plată, „CGI” |

Regulă de dozaj: ceața sub `density=0.01`; bloom cu prag ≥ 2; softbox-ul pentru aur ~550-900 W (peste, fața
iese crem); pentru plastic ~220 W (lacul spală culoarea); pentru crom ~40 W + benzile.
