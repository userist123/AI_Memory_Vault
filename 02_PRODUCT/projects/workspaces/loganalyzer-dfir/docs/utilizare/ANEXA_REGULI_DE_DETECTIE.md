# Anexă: regulile de detecție livrate cu aplicația

> Lista de mai jos este generată din regulile livrate cu această versiune.

<!-- Nu se editează de mână: se schimbă regula și se regenerează (`LA_UPDATE_DOCS=1 dotnet test --filter RuleAnnexTests`). -->

## Cum se citesc rezultatele

- O potrivire arată că un eveniment sau un fișier îndeplinește criteriile regulii. **Nu dovedește** intenția, reușita operației sau compromiterea stației.
- Lipsa potrivirilor nu dovedește că stația este curată: dacă jurnalul cerut nu există sau nu este activat, regula nu are ce citi. Un program redenumit sau o comandă scrisă altfel pot scăpa.
- Potrivirile de nivel ridicat apar în raport și la „Ce trebuie explicat sau îndreptat”.
- Nivelul spune cât de grav ar fi lucrul căutat; încrederea spune cât de mult se poate conta pe regulă. O regulă a cărei stare (câmpul `status`) nu este `stable` sau `test` dă cel mult încredere medie, și raportul spune acest lucru la fiecare potrivire. La fel pentru o regulă proprie care nu declară nicio stare.
- **Regulile adăugate la 2026-12-22 (starea „experimental”) au fost testate numai pe evenimente și fișiere sintetice, construite pentru test.** Nu au fost rulate pe un incident real.
  Cele trei reguli mai vechi (Defender 1116/1117, serviciu instalat dintr-un folder de utilizator, proiect MSBuild) au validarea descrisă în documentația tehnică de detecție.
- Recunoașterea în serie (mai multe comenzi diferite de descoperire), dezactivarea AMSI în scripturi și ștergerea copiilor de umbră sunt acoperite de regulile investigației complete, nu de fișierele de mai jos.

## Reguli pentru jurnale (Sigma)

### Cerere de afișare în clar a parolei unei rețele Wi-Fi

- **Ce caută:** Netsh cerând profilul unei rețele fără fir împreună cu cheia în clar. Parola rețelei este afișată sau exportată. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1016.002
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Suport tehnic care recuperează parola unei rețele pentru un alt dispozitiv; Migrarea profilurilor Wi-Fi pe alt calculator.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_netsh_wlan_key_clear.yml`

### Cerere de atașare a unei comenzi la un transfer BITS, de rulat la terminarea lui

- **Ce caută:** Bitsadmin setând o linie de comandă pe care serviciul BITS o rulează la încheierea unui transfer. Poate păstra un program care pornește din nou fără alte urme vizibile. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1197
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Puține aplicații de distribuire folosesc această opțiune; verificați comanda atașată.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_bitsadmin_notify_command.yml`

### Cerere de copie a bazei de conturi a domeniului cu ntdsutil (mediu de instalare)

- **Ce caută:** Ntdsutil cu opțiunile de creare a unui mediu de instalare (IFM). Copia conține baza Active Directory, cu amprentele parolelor tuturor conturilor din domeniu. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1003
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Pregătirea legitimă a unui controler de domeniu nou din mediu de instalare.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_ntdsutil_ifm.yml`

### Cerere de copiere a memoriei procesului LSASS cu un instrument de tip procdump

- **Ce caută:** Un instrument de copiere a memoriei proceselor (procdump sau unul cu aceiași parametri) pornit cu LSASS ca țintă. Poate însemna o încercare de a obține parolele din memorie. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1003.001
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Analiza unei defecțiuni a procesului LSASS cerută de suportul producătorului.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_lsass_dump_tool.yml`

### Cerere de copiere a memoriei unui proces prin biblioteca comsvcs

- **Ce caută:** O linie de comandă care cere bibliotecii comsvcs din Windows să scrie memoria unui proces într-un fișier. Poate însemna o încercare de a obține parolele din memoria procesului LSASS. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1003.001
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Diagnosticul unui program blocat, făcut de un administrator sau de echipa de suport (rar prin această bibliotecă).
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_lsass_dump_comsvcs.yml`

### Cerere de copiere între stație și un depozit la distanță cu rclone sau unelte MEGA

- **Ce caută:** Rclone cu o operație de copiere, mutare sau sincronizare care numește o țintă la distanță, ori o unealtă MEGA de încărcare. Regula nu deosebește sensul: se vede și o descărcare de pe depozit. Când ținta la distanță este destinația, datele pleacă de pe stație. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1567.002
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Backup în cloud configurat de administrator.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_cloud_sync_tool_upload.yml`

### Cerere de creare a unei arhive cu parolă (rar sau 7-Zip)

- **Ce caută:** Rar, WinRAR sau 7-Zip adăugând fișiere într-o arhivă protejată cu parolă. Datele adunate astfel nu mai pot fi inspectate pe traseu. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția. Ce scapă: parola cerută la tastatură (-p sau -hp fără valoare), care nu apare în linia de comandă.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1560
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Backup protejat cu parolă; Trimiterea de documente în arhivă cu parolă, cerută de procedura organizației.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_archive_with_password.yml`

### Cerere de creare a unui proces pe alt calculator prin WMI

- **Ce caută:** Wmic cu un calculator țintă (/node) cerând crearea unui proces pe el. Poate însemna rulare de comenzi în altă stație. Se citesc numai țintele scrise înainte de „process call create”; comanda se potrivește când cel puțin una nu este localhost, 127.0.0.1 sau punct; o comandă care își numește propria stație prin numele ei se potrivește totuși. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1047
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Administrare de la distanță cu scripturi wmic, în organizațiile care le mai folosesc.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_wmi_remote_process_create.yml`

### Cerere de creare a unui proces prin WMI pe această stație

- **Ce caută:** Wmic cerând crearea unui proces pe stația însăși: fără /node înainte de „process call create” sau cu toate țintele de acolo localhost, 127.0.0.1 ori punct (o țintă scrisă cu numele stației este socotită alt calculator). Procesul pornește din serviciul WMI, fără legătură vizibilă cu cel care l-a cerut. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1047
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Scripturi de administrare și de inventar mai vechi.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_wmi_process_create.yml`

### Cerere de căutare a cuvântului parolă în fișiere, în toate subfolderele

- **Ce caută:** Findstr căutând recursiv cuvinte precum password sau parola în fișiere de configurare și text. Poate însemna strângerea de parole lăsate în clar. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1552.001
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Audit intern al parolelor scrise în fișiere; Dezvoltator care își caută un parametru în configurări.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_findstr_password_files.yml`

### Cerere de căutare a parolelor lăsate în politicile de grup (cpassword)

- **Ce caută:** O căutare a atributului cpassword, în care vechile preferințe din politicile de grup păstrau parole ce pot fi descifrate. Poate însemna căutarea de parole în SYSVOL. Nu dovedește că s-a găsit vreo parolă: se vede cererea de căutare, nu rezultatul.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat); PowerShell 4104 (Script Block Logging)
- **Tehnica MITRE ATT&CK:** T1552.006
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Audit de securitate care caută tocmai aceste parole, ca să le elimine.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_gpp_cpassword_search.yml`

### Cerere de decodare a unui fișier cu certutil

- **Ce caută:** Certutil cu opțiunea de decodare Base64 sau hexazecimală. Este folosită pentru a reconstitui un program adus sub formă de text. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1140
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Administrarea certificatelor exportate ca text (Base64); Instalatoare care își despachetează astfel fișiere.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_certutil_decode.yml`

### Cerere de dezactivare a mediului de recuperare Windows sau de ștergere a copiilor de rezervă cu wbadmin

- **Ce caută:** Reagentc cu dezactivarea mediului de recuperare ori wbadmin cerând ștergerea copiilor de rezervă. Face mai grea refacerea stației. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1490
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Pregătirea imaginilor de sistem și operații de partiționare; Rotația copiilor de rezervă de către administrator.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_recovery_environment_off.yml`

### Cerere de listare a parolelor memorate de Windows (cmdkey sau vaultcmd)

- **Ce caută:** Comanda de afișare a intrărilor din depozitul de parole Windows. Poate fi o pregătire pentru folosirea lor; comanda nu afișează parolele. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1555.004
- **Nivel:** scăzut
- **Cauze legitime cunoscute:** Depanare de către suport pentru o parolă memorată greșit; Scripturi de inventar.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_stored_credential_listing.yml`

### Cerere de mutare a unei sesiuni de lucru cu tscon

- **Ce caută:** Tscon cerând mutarea unei sesiuni de lucru către altă consolă. Cu drepturi de sistem, permite intrarea în sesiunea altui utilizator fără parola lui. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1563
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Administratori care păstrează deschisă sesiunea propriei mașini virtuale după deconectare.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_tscon_session_takeover.yml`

### Cerere de pornire indirectă a unui program prin forfiles sau pcalua

- **Ce caută:** Forfiles sau pcalua folosite ca să pornească alt program. Lanțul de procese ascunde cine a cerut de fapt pornirea. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1202
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Asistentul de compatibilitate Windows (pcalua) la pornirea unor instalatoare vechi; Scripturi de întreținere care aplică un program pe fiecare fișier.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_indirect_launcher.yml`

### Cerere de preluare a unui fișier de la o adresă cu certutil

- **Ce caută:** Certutil cu opțiunea de preluare a unei adrese web. Utilitarul de certificate poate fi folosit ca să descarce fișiere pe lângă controalele obișnuite. Ștergerea unei intrări din memoria de adrese (ultimul cuvânt „delete”, cum face curățarea listelor de revocare) nu se potrivește. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1105
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Scripturi de administrare care verifică sau descarcă liste de revocare ori certificate de la o adresă.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_certutil_download.yml`

### Cerere de rulare a unui script VBS sau JS din Downloads ori dintr-un folder temporar

- **Ce caută:** Wscript sau cscript rulând un fișier de script aflat în Downloads sau Temp. Așa rulează multe scripturi primite ca atașament ori descărcate. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1059
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Instalatoare care extrag un script în folderul temporar și îl rulează.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_script_host_download_temp.yml`

### Cerere de salvare a bazei de conturi (SAM) sau a secretelor sistemului (SECURITY) din registru

- **Ce caută:** Comanda reg cu operația de salvare (save) sau de export a cheii SAM sau SECURITY într-un fișier. Fișierul rezultat permite extragerea amprentelor parolelor și a secretelor păstrate de sistem. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția. Ce scapă: copierea fișierelor de registru cu alte unelte, de exemplu esentutl /y /vss …\config\SAM.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1003.002
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Copie de siguranță a registrului făcută de un instrument de backup sau de un administrator înaintea unei intervenții.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_reg_save_sam_security.yml`

### Cerere de salvare a cheii SYSTEM din registru

- **Ce caută:** Comanda reg cu operația de salvare a întregii chei SYSTEM. Singură este o operație de administrare; împreună cu salvarea SAM permite descifrarea parolelor, de aceea este arătată ca element de context. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1003
- **Nivel:** scăzut
- **Cauze legitime cunoscute:** Colectarea de probe făcută chiar de această aplicație (salvează cheia SYSTEM în dosarul cazului); Backup al registrului înaintea unei intervenții.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_reg_save_system.yml`

### Cerere de scriere în cheile folosite pentru ocolirea confirmării UAC (ms-settings sau mscfile)

- **Ce caută:** O comandă, un script sau o scriere în registru care pune o comandă în cheia shell\open\command pentru ms-settings ori mscfile. Programe Windows cu drepturi ridicate citesc aceste chei și pot porni astfel altceva fără întrebare. Nu dovedește că ocolirea a reușit sau că un program a primit drepturi.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat); Sysmon 13 (numai unde Sysmon este instalat); PowerShell 4104 (Script Block Logging)
- **Tehnica MITRE ATT&CK:** T1548.002
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Instrumente de testare a securității folosite cu aprobare; Scripturi de întreținere care refac asocierea implicită a fișierelor .msc.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_uac_shell_open_keys.yml`

### Cerere de transfer de fișiere cu bitsadmin

- **Ce caută:** Bitsadmin cerând serviciului BITS să transfere un fișier de la o adresă web. Transferul continuă în fundal și după închiderea comenzii. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1197
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Instalatoare și scripturi de distribuire de software care folosesc BITS.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_bitsadmin_transfer.yml`

### Cerere de trimitere a unui fișier către un server cu curl

- **Ce caută:** Curl cu o opțiune de încărcare a unui fișier local. Datele din fișier pleacă spre adresa din comandă. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1048
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Scripturi care trimit jurnale sau rezultate către un serviciu propriu; Dezvoltatori care testează o interfață web.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_curl_upload.yml`

### Cerere de urmărire a sesiunii unui alt utilizator (mstsc shadow)

- **Ce caută:** Clientul Remote Desktop pornit în modul de urmărire a unei sesiuni existente. Se poate vedea sau controla ecranul altui utilizator. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1563
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Asistență tehnică acordată cu acordul utilizatorului.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_mstsc_shadow.yml`

### Cerere de urmărire a sesiunii unui alt utilizator fără cererea acordului lui

- **Ce caută:** Clientul Remote Desktop în modul de urmărire cu opțiunea care sare peste cererea de acord. Utilizatorul urmărit nu este întrebat. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1563
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Asistență pe servere unde politica organizației permite urmărirea fără acord.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_mstsc_shadow_no_consent.yml`

### Comandă care cere scrierea rezultatului pe partajarea ADMIN$ a aceleiași stații

- **Ce caută:** O comandă care își trimite ieșirea într-un fișier din ADMIN$ prin adresa locală, cu nume ce începe cu două liniuțe de subliniere. Este forma folosită de unelte care rulează comenzi de la distanță prin WMI. Nu dovedește de unde a venit comanda; căutați autentificările de rețea din același moment.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1047, T1021.002
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Nu se cunoaște o folosire obișnuită a acestei forme.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_wmi_output_to_admin_share.yml`

### Comandă care numește fișierele de parole dintr-o copie de umbră a volumului

- **Ce caută:** O linie de comandă care numește, într-o copie de umbră a volumului, baza conturilor (ntds.dit) sau fișierele SAM, SYSTEM ori SECURITY. Este o cale de a copia fișiere pe care sistemul le ține blocate. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1003
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Instrumente de backup sau de investigație care lucrează din copii de umbră.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_shadow_copy_credential_files.yml`

### Comandă care numește o copie de memorie LSASS

- **Ce caută:** Un fișier de tip .dmp al cărui nume începe cu lsass, numit într-o linie de comandă sau creat pe disc. Așa numesc Task Manager și alte instrumente copia memoriei LSASS, din care se pot extrage parole. Nu dovedește că fișierul conține parole, că a fost copiat de pe stație sau folosit; numele poate fi ales de oricine.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat); Sysmon 11 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1003.001
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Raportarea erorilor Windows configurată să păstreze copii ale proceselor care se opresc; Fișier cerut de suportul producătorului pentru o defecțiune.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_lsass_dump_file.yml`

### Comandă de pornire a unui tunel spre Internet (ngrok, chisel sau frp)

- **Ce caută:** Ngrok, chisel sau frp pornit cu parametri de tunel. Asemenea programe fac un serviciu local accesibil din afară. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1572
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Dezvoltatori care testează o aplicație web de pe stația proprie; Acces aprobat printr-un server de tunel al organizației.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_tunnel_tools.yml`

### Driver încărcat sau instalat cu numele unuia cunoscut ca abuzat

- **Ce caută:** Un driver al cărui nume de fișier este cunoscut public pentru vulnerabilități folosite la obținerea drepturilor de nucleu sau la oprirea protecțiilor. Lista este scurtă și se bazează numai pe nume. Nu dovedește că driverul este varianta vulnerabilă sau că a fost abuzat; verificați versiunea, semnătura și programul care l-a instalat.
- **Jurnal necesar:** System 7045; Sysmon 6 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1068
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Programe de monitorizare a plăcii video, a ventilatoarelor sau de actualizare firmware care instalează chiar aceste drivere.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_known_abused_driver.yml`

### InstallUtil pornit pe un fișier dintr-un folder în care scriu utilizatorii

- **Ce caută:** InstallUtil (din .NET) aplicat unei biblioteci sau unui program din AppData, Temp, Public sau Downloads. Codul din fișier rulează prin acest program semnat. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1218.004
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Stații de dezvoltare .NET; Instalatoare care înregistrează un serviciu din folderul temporar.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_installutil_user_folder.yml`

### Microsoft Defender a detectat o amenințare

- **Ce caută:** Defender a raportat detectarea (1116) sau acțiunea asupra (1117) unui program malițios sau nedorit.
- **Jurnal necesar:** Microsoft Defender 1116; Microsoft Defender 1117
- **Tehnica MITRE ATT&CK:** T1204
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Fișiere de test antivirus (EICAR) sau instrumente de administrare pe care Defender le încadrează ca nedorite.
- **Starea regulii:** stabilă
- **Fișierul regulii:** `sigma/win_defender_threat_detected.yml`

### RegAsm sau RegSvcs pornit pe un fișier dintr-un folder în care scriu utilizatorii

- **Ce caută:** RegAsm sau RegSvcs (din .NET) aplicat unei biblioteci din AppData, Temp, Public sau Downloads. Codul din bibliotecă poate rula prin aceste programe semnate. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1218
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Stații de dezvoltare .NET; Instalatoare de suplimente Office care înregistrează biblioteci per utilizator.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_regasm_regsvcs_user_folder.yml`

### SQL Server a pornit linia de comandă, PowerShell sau comanda „net”

- **Ce caută:** Procesul SQL Server a pornit cmd, PowerShell sau comanda „net” (maparea unui folder partajat de pe un server numit nu se socotește), de obicei prin xp_cmdshell, fără o comandă de recunoaștere cunoscută în textul comenzii. Joburile și întreținerea fac adesea același lucru. Nu dovedește ce a făcut procesul pornit, cine a cerut pornirea sau că serverul a fost compromis.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1059.003, T1059.001
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Sarcini de întreținere care mută sau șterg fișiere de backup; Joburi ale bazei de date care rulează scripturi PowerShell.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_sqlserver_starts_shell.yml`

### SQL Server a pornit o comandă de recunoaștere sau o conectare la o partajare administrativă

- **Ce caută:** Procesul SQL Server a pornit (direct sau prin cmd ori PowerShell) o comandă care află contul, sistemul sau rețeaua, ori o conectare la o partajare administrativă (C$, ADMIN$, IPC$), de obicei prin xp_cmdshell. Poate însemna comenzi rulate printr-o injecție SQL sau cu un cont de bază de date compromis. Nu dovedește ce a făcut procesul pornit, cine a cerut pornirea sau că serverul a fost compromis.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1505
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Sarcini de întreținere ale bazei de date care rulează asemenea comenzi.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_sqlserver_starts_recon.yml`

### Script PowerShell care conține numele funcțiilor de citire a tastelor

- **Ce caută:** Un bloc de script care declară din user32 funcțiile de citire a stării tastelor sau de interceptare a tastaturii. Asemenea funcții permit înregistrarea a tot ce se tastează. Nu dovedește că s-au înregistrat taste sau că au fost trimise undeva: se vede textul scriptului.
- **Jurnal necesar:** PowerShell 4104 (Script Block Logging)
- **Tehnica MITRE ATT&CK:** T1056.001
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Scripturi de automatizare care reacționează la o combinație de taste.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/ps_keylogger_apis.yml`

### Serviciu sau driver instalat dintr-o locație scriabilă de utilizatori

- **Ce caută:** System 7045 cu ImagePath în AppData, Temp sau Users\Public. Instrumentele legitime care își extrag driverul în Temp declanșează și ele regula.
- **Jurnal necesar:** System 7045
- **Tehnica MITRE ATT&CK:** T1543.003
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Instrumente de diagnostic și instalatoare care își extrag driverul sau serviciul în Temp ori AppData.
- **Starea regulii:** stabilă
- **Fișierul regulii:** `sigma/win_system_service_installed_userpath.yml`

### Un proces de server web a pornit linia de comandă sau comanda „net”

- **Ce caută:** Procesul unui server web a pornit cmd sau comanda „net”, fără o comandă de recunoaștere cunoscută în textul comenzii (maparea unui folder partajat de pe un server numit nu se socotește). Poate fi o pagină care rulează comenzi primite din rețea sau o funcție a aplicației. Nu dovedește ce a făcut procesul pornit, cine a cerut pornirea sau că serverul a fost compromis.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1505.003
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Aplicații web care apelează utilitare externe (conversie de documente, generare de imagini); Scripturi CGI.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_webserver_starts_shell.yml`

### Un proces de server web a pornit o comandă de recunoaștere, PowerShell sau o conectare la o partajare administrativă

- **Ce caută:** Procesul unui server web (IIS, Apache, nginx, PHP, Tomcat) a pornit PowerShell ori o comandă care află contul, sistemul sau rețeaua, sau o conectare la o partajare administrativă (C$, ADMIN$, IPC$). Este comportamentul obișnuit al unei pagini de control plantate pe server (web shell). Nu dovedește ce a făcut procesul pornit, cine a cerut pornirea sau că serverul a fost compromis.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1505.003
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Aplicații web de administrare care rulează intenționat asemenea comenzi.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_webserver_starts_recon.yml`

### Un program Office sau un cititor PDF a pornit PowerShell ori un interpretor de scripturi

- **Ce caută:** Un program de documente a pornit PowerShell, wscript, cscript, mshta sau un utilitar de descărcare. Este tiparul unui document care rulează cod la deschidere. Nu dovedește că documentul este rău intenționat și nici ce a făcut procesul pornit.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1204.002
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Suplimente și macrocomenzi interne care pornesc scripturi.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_office_starts_script_host.yml`

### Un program Office sau un cititor PDF a pornit linia de comandă

- **Ce caută:** Un program de documente a pornit cmd. Poate fi un document care rulează comenzi la deschidere. Nu dovedește că documentul este rău intenționat și nici ce a făcut procesul pornit.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1204.002
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Suplimente Office și macrocomenzi interne care pornesc comenzi; Cititoare PDF care deschid un fișier atașat prin linia de comandă.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_office_starts_shell.yml`

### Un program Windows cu ridicare automată a drepturilor a pornit un interpretor

- **Ce caută:** Fodhelper, computerdefaults sau eventvwr au pornit o linie de comandă, PowerShell sau alt interpretor. În mod normal aceste programe nu fac asta; este rezultatul tipic al unei ocoliri UAC. Nu dovedește ce a făcut procesul pornit.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1548.002
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Nu se cunoaște o folosire obișnuită; verificați cheile shell\open\command ale utilizatorului.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_uac_autoelevated_child.yml`

### mshta pornit cu o adresă web sau cu un script scris în linia de comandă

- **Ce caută:** Mshta primind o adresă web ori un script direct ca parametru. Codul rulează în afara browserului, cu drepturile utilizatorului. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1218.005
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Aplicații interne vechi care deschid pagini HTA de pe un server al organizației.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_mshta_url_or_inline.yml`

### msiexec pornit cu un pachet de la o adresă web

- **Ce caută:** Windows Installer primind ca pachet o adresă web. Pachetul se instalează direct de pe server, fără să fie salvat de utilizator. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1218.007
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Instalatoare oficiale și instrumente de distribuire care instalează direct de pe un server.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_msiexec_remote_package.yml`

### regsvr32 pornit cu adresa unui script de la distanță

- **Ce caută:** Regsvr32 cu o adresă web ca parametru de instalare. Un program semnat al Windows poate astfel să aducă și să ruleze un script. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1218.010
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Componente vechi care se înregistrează dintr-o adresă internă (foarte rar).
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_regsvr32_remote_scriptlet.yml`

### rundll32 pornit cu un script scris în linia de comandă

- **Ce caută:** Rundll32 primind cod de tip script ca parametru, nu o bibliotecă obișnuită. Este o cale de a rula cod printr-un program semnat al Windows. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1218.011
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Foarte rar în software vechi; verificați programul părinte.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_rundll32_inline_script.yml`

### ssh sau plink pornit cu opțiunea de tunel invers

- **Ce caută:** Un client SSH cerând ca un port de pe serverul îndepărtat să ajungă înapoi în rețeaua stației (opțiunea -R). Poate da acces din afară trecând de firewall. Nu dovedește că operația a reușit: linia de comandă arată cererea, nu rezultatul, și nu arată singură intenția.
- **Jurnal necesar:** Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă); Sysmon 1 (numai unde Sysmon este instalat)
- **Tehnica MITRE ATT&CK:** T1572
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Administratori care își deschid un tunel de asistență; Unelte de dezvoltare care publică temporar un serviciu local.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `sigma/win_ssh_reverse_tunnel.yml`

## Reguli pentru fișiere (YARA)

Se aplică numai fișierelor aduse ca probe fără un cititor dedicat, de cel mult 256 MB.

### Proiect MSBuild care ascunde numele tipului .NET apelat prin referințe numerice XML

- **Ce caută:** Fișier de proiect MSBuild în care o funcție de proprietate System are numele tipului scris cu referințe de caractere XML. Potrivirea arată conținutul fișierului; nu dovedește că proiectul a fost rulat.
- **Jurnal necesar:** niciunul; se citește conținutul fișierului
- **Tehnica MITRE ATT&CK:** T1127.001
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Nu se cunoaște o folosire obișnuită; un generator de proiecte care codifică inutil caracterele ar fi singura cauză cinstită.
- **Starea regulii:** încercată pe date reale
- **Fișierul regulii:** `yara/msbuild_obfuscation.yar`, regula `MSBuild_PropertyFunction_EntityObfuscation`

### Fișier care conține o comandă de descărcare și rulare de cod din memorie

- **Ce caută:** Fișier în care, pe același rând, o funcție de descărcare de pe web este legată de funcția care execută un text drept cod. Codul rulează fără să fie salvat ca fișier. Nu dovedește că scriptul a fost rulat și nici ce s-ar fi descărcat.
- **Jurnal necesar:** niciunul; se citește conținutul fișierului
- **Tehnica MITRE ATT&CK:** T1059.001
- **Nivel:** mediu
- **Cauze legitime cunoscute:** Scripturi oficiale de instalare a unor unelte (manageri de pachete, SDK-uri); scripturi de distribuire ale administratorului.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `yara/script_download_execute.yar`, regula `Script_Download_And_Run_In_Memory`

### Fișier PHP care trimite date din cererea web unei funcții de execuție

- **Ce caută:** Fișier PHP în care o funcție de execuție de cod sau de comenzi primește direct date din cererea web. Este forma obișnuită a unui web shell. Nu dovedește că fișierul a fost accesat sau că a rulat vreo comandă.
- **Jurnal necesar:** niciunul; se citește conținutul fișierului
- **Tehnica MITRE ATT&CK:** T1505.003
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Unelte de administrare sau de depanare PHP lăsate intenționat pe server; exemple didactice despre vulnerabilități.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `yara/web_shells.yar`, regula `WebShell_PHP_RequestExecution`

### Pagină ASP.NET cu cod care rulează comenzi din cererea web

- **Ce caută:** Pagină sau handler ASP.NET care citește din cererea web și pornește interpretorul de comenzi ori evaluează textul primit. Este forma obișnuită a unui web shell. Nu dovedește că pagina a fost accesată.
- **Jurnal necesar:** niciunul; se citește conținutul fișierului
- **Tehnica MITRE ATT&CK:** T1505.003
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Pagini interne de administrare care pornesc comenzi pe baza unor parametri.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `yara/web_shells.yar`, regula `WebShell_ASPX_RequestExecution`

### Pagină JSP cu cod de pornire a proceselor care citește cererea web

- **Ce caută:** Pagină JSP care citește un parametru sau un antet din cerere și pornește un proces pe server. Este forma obișnuită a unui web shell. Nu dovedește că pagina a fost accesată.
- **Jurnal necesar:** niciunul; se citește conținutul fișierului
- **Tehnica MITRE ATT&CK:** T1505.003
- **Nivel:** ridicat
- **Cauze legitime cunoscute:** Pagini interne de diagnostic care rulează comenzi pe baza unor parametri.
- **Starea regulii:** experimentală (încercată numai pe date de probă; cel mult încredere medie)
- **Fișierul regulii:** `yara/web_shells.yar`, regula `WebShell_JSP_RequestExecution`

