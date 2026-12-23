# Politica de securitate

## Raportarea vulnerabilităților

Nu deschide issue-uri publice pentru vulnerabilități. Contactează direct furnizorul, la contactul de suport primit cu produsul, și include versiunea afectată, pașii de reproducere și impactul estimat.

## Modelul de securitate al aplicației

- **Date la rest**: baza de date de lucru este criptată cu AES-256, în formatul SQLCipher 4 (biblioteca SQLite3 Multiple Ciphers); secretele sunt protejate cu Windows DPAPI (unele per utilizator Windows, cheia jurnalului de autentificare per calculator). Folderele de caz și rapoartele **nu** sunt criptate de aplicație; folosiți BitLocker.
- **Acces**: autentificare obligatorie (card și PIN; parolă numai pentru administratorul principal) și jurnal de autentificare înlănțuit și sigilat cu cheie.
- **Integritatea probelor**:
  - SHA-256 la primire;
  - probele brute sunt marcate doar-citire;
  - lanț de custodie (CSV + JSONL) și jurnal de audit per caz (înlănțuit, fără cheie);
  - golurile de probă sunt raportate explicit (NOT_AVAILABLE / FAILED / PARTIAL), nu ascunse.
- **Integritatea programului**:
  - bibliotecile native sunt verificate la pornire după un manifest încorporat;
  - pornirea ca administrator dintr-un folder în care utilizatorii obișnuiți pot scrie este refuzată;
  - folderul de date `%ProgramData%\LogAnalyzer` este numai pentru Administratori și SYSTEM: conturile standard nu au niciun drept, nici citire (cine poate citi un fișier îl poate și ține deschis). Drepturile mai largi ale unei versiuni anterioare sunt retrase la prima pornire, iar schimbarea se trece în audit;
  - pachetul are `SHA256SUMS`, SBOM și un fișier `.sha256` pentru arhivă.
- **Semnătură Authenticode**: executabilul este semnat **numai** când furnizorul a configurat semnarea (certificat și marcă temporală). O versiune semnată conține amprenta certificatului editorului și, la fiecare pornire, verifică singură că acel certificat a semnat exact acest fișier (amprenta Authenticode SHA-256/384/512, un singur semnatar, nimic adăugat după semnătură); refuză să pornească dacă executabilul a fost modificat, resemnat cu alt certificat sau dacă Windows raportează certificatul revocat ori marcat explicit ca neîncrezător. Dacă lipsește de pe stație numai lanțul de certificate (obișnuit pe o stație izolată) sau certificatul este în afara valabilității, programul pornește și spune aceasta. Verificarea nu folosește rețeaua și nu verifică revocarea online. Nu este o protecție DRM: cine poate modifica programul poate elimina și verificarea. Fără semnătură se poate verifica integritatea, nu autorul, iar SmartScreen poate afișa un avertisment.
- **Licențiere offline**:
  - licența este legată de Hardware ID, de modul și de capabilități și are dată de expirare;
  - este semnată ECDSA P-256 cu o cheie privată ținută offline; aplicația are doar cheia publică și refuză orice licență fără ea;
  - la expirare, aplicația pornește numai în citire; dezactivarea unui cont sau a unui card și importul unei liste de revocare rămân posibile;
  - schema veche (hash cu salt inclus în binar) a fost eliminată; cheile emise cu ea sunt refuzate;
  - licențele `LA1` (fără modul) sunt acceptate numai de Insula; instrumentele de emitere produc numai `LA2`;
  - nu există retragere de la distanță a unei licențe;
  - este un control contractual, nu o protecție tare: cine controlează calculatorul poate modifica programul și ocoli verificarea;
  - instrumentele de emitere (`LogAnalyzer.LicenseManager`, `LogAnalyzer.KeyGen`, `Generate-LicenseKey.ps1`) nu se livrează clienților;
  - fișierele `license.lic` nu se includ în pachete (CI-ul și instalatorul verifică acest lucru).
- **Instalare**: instalatorul verifică fișierele după `SHA256SUMS`. Aceasta dovedește integritatea față de pachetul primit; autenticitatea o dovedește numai o semnătură Authenticode.
- **CI/CD**: actions fixate pe SHA; permisiuni `contents: read`; versiuni de pachete blocate; verificare de vulnerabilități cunoscute.

## Limitări cunoscute

- Controalele oferă integritate și trasabilitate la nivel de aplicație. Nu reprezintă certificare sau acreditare ORNISS, ISO/IEC 27037, Common Criteria sau un mecanism juridic de inalterabilitate.
- Un administrator local controlează stația; aplicația poate evidenția modificări, nu le poate împiedica.
- DPAPI leagă secretele de contul Windows. Mutarea pe alt cont sau pe altă stație nu le păstrează.
- Hardware ID-ul depinde de procesor și de seria plăcii de bază. Dacă seria plăcii de bază este generică sau goală, se folosește identificatorul SMBIOS (UUID) al calculatorului. Dacă una dintre aceste valori se schimbă, licența trebuie reemisă.
- Rapoartele sesiunii poartă amprentele calculate la import, fără reverificare. Reverificarea o face raportul de caz din pagina Investigație.
- Lista completă: `docs/utilizare/NOTE_DE_LANSARE.md`.

## Versiuni suportate

| Versiune | Suport |
|----------|--------|
| 1.1.0 | remedieri de securitate până la data din Anexa de comandă a contractului (clauza 11) |
| 1.0.0 | remedieri de securitate până la data din Anexa de comandă a contractului (clauza 11) |
| versiunile anterioare (de dezvoltare și demonstrație) | fără suport |
