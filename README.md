# BLAHHH pro CS2 s texturami z CS:GO

Základem je [autorův remake pro CS2](https://steamcommunity.com/sharedfiles/filedetails/?id=3575351647). Textury pocházejí z [původní mapy BLAHHH pro CS:GO](https://steamcommunity.com/sharedfiles/filedetails/?id=180088707) a z místní instalace CS:GO Legacy. Úprava je dostupná samostatně ve Workshopu i jako balíček pro místní instalaci.

## Spuštění

Ve Workshopu otevři [BLAHHH – CS:GO Textures](https://steamcommunity.com/sharedfiles/filedetails/?id=3866115324). Pro místní instalaci zadej v konzoli CS2 `map blahhh`.

Pro přenos na jiný počítač rozbal `dist/blahhh-original-textures.zip` do složky `Counter-Strike Global Offensive/game/csgo`. V adresáři `maps` musí být vedle sebe oba soubory.

- `blahhh.vpk` obsahuje hlavní mapu a sdílené materiály.
- `blahhh_skybox.vpk` obsahuje rotující 3D oblohu.

Pokud už v cílové složce soubory těchto jmen máš, před instalací je zálohuj. Lokální úpravu lze odebrat odstraněním těchto dvou kopií.

## Co se změnilo

Start CT je v remaku posunutý. Při [přiřazování textur](tools/assign.py) se proto poloha chodby přepočítá do souřadnic CS:GO. Boční stěny, strop a podlaha mají původní bílou texturu `nmb_white` ve stejném měřítku jako v CS:GO. Na obou koncích chodby je kovový materiál `ironmetal01`.

Křik při průchodu dveřmi je slyšet jen v jejich okolí. [Úprava zvuků](tools/Map/DoorSounds.cs) zachovává polohu každého ze tří zdrojů a používá dosah nastavený v remaku. Hlasitost klesá až na nulu ve vzdálenosti 400 herních jednotek u prvních dveří a 350 u dalších dvou. Samostatný zvuk po výbuchu bomby zůstává stejný jako v originálu.

Pro každou plochu porovnává nástroj polohu, orientaci a hranice s geometrií CS:GO. Kde se povrchy shodují, přebírá také původní souřadnice textur. Pokud jeden materiál remaku nahrazuje více původních povrchů, rozdělí jejich vykreslování podle trojúhelníků. Při zápisu se kontroluje zachování geometrie, indexů i souřadnic osvětlení.

[Tabulka přiřazení](dist/materials.tsv) uvádí vstupní materiál CS2, zdroj v CS:GO, výsledný materiál a počet trojúhelníků. Ve výsledných modelech se nahradilo všech 54 používaných vlastních materiálů `materials/blahhh_*.vmat` a další povrchy z knihovny CS2. Celkem jde o 95 664 trojúhelníků ve 211 modelech. Součástí úpravy jsou také animované textury, samostatné části obrazů, hvězdná obloha a projekce domů na nově postavené fasády.

Nové části architektury mají nejbližší odpovídající materiál z CS:GO podle [pravidel pro BLAHHH](tools/materials.txt). U objektů bez přímého protějšku, například nových rekvizit, vegetace a částicových efektů, zůstává provedení z CS2. Remake má jinou geometrii a osvětlení. Některé původní povrchy v něm chybějí, například dvojice rozbitných objektů `meat1` a `meat2`. Červené rámečky, které v CS:GO vznikaly průhlednou texturou `nmb_outline`, používají v remaku samostatnou geometrii s původním červeným materiálem `nmb_red`.

## Ověření

- Oba VPK prošly kontrolou integrity a závislostí nových materiálů. Nástroj po opětovném načtení kontroluje přiřazení materiálů a shodu dat modelů kromě souřadnic textur. U 437 souborů včetně navigace, fyziky a světelných map se ověřila shoda kontrolních součtů s podklady remaku.
- Kontrola mapy ověřuje i propojení všech tří spouštěčů s `point_soundevent`, polohy zdrojů, použitou nahrávku a průběh útlumu. V testovací kopii spustil bot u každých dveří otevření a příslušný zvuk. Záznam SourceTV potvrdil souřadnice všech tří zdrojů. Všech 65 startovních pozic hráčů leží mimo dosah křiku.
- Poslech v herním klientovi zbývá ověřit. Jeden hráč projde dveřmi a druhý zůstane na vzdáleném startu. Křik má slyšet pouze hráč u dveří.
- Lokální dedikovaný server CS2 načetl oba balíčky a spustil hru s deseti boty. Stejně jako u kontrolního spuštění původních map hlásil varování pro tři světelné mapy a hodnoty `RenderMode_t`. U obou verzí se při testování objevilo také hlášení navigace `Ray did not exit nav area`.
- Soubor `dist/kontrola.png` v místní pracovní kopii porovnává čtyři pohledy na geometrii obou verzí se stejnými převedenými texturami. Jde o pomocné vykreslení bez herního osvětlení a efektů. Grafický klient na testovacím stroji nenašel podporovaný zobrazovací adaptér, takže vzhled přímo ve hře zůstává k ověření.

## Opakované sestavení

Na Windows je potřeba Git, .NET SDK 11, CS2 Workshop Tools, instalace CS:GO Legacy a místní kopie obou položek Workshopu. [Sestavovací skript](tools/Build.ps1) kontroluje verze vstupů přes SHA-256. Do `.build` obstará uv, Python, jeho knihovny a [CS2-Porter v2.85.0](https://github.com/bcanusar/CS2-Porter/tree/v2.85.0) pro převod materiálů. Projekt .NET používá [ValveResourceFormat](https://github.com/ValveResourceFormat/ValveResourceFormat). Sestavení pracuje v dočasném add-onu a výstupy zapisuje do `dist`.

```powershell
.\tools\Build.ps1
```

Jinou knihovnu Steamu můžeš určit přes `-SteamApps` a adresář obsahující původní `pak01_dir.vpk` přes `-LegacyGame`. Na tomto stroji byl pro kompilaci použit softwarový Vulkan z Mesa3D.

```powershell
.\tools\Build.ps1 -Mesa "$env:USERPROFILE\scoop\apps\mesa3d\current\x64" -TestServer
```

Volitelný [test serveru](tools/Test-Map.ps1) vyžaduje ukončené CS2. Používá lokální adresu, režim `-insecure` a log `.build/server.log`. Po skončení obnoví předchozí konzolový log a odstraní jen vlastní dočasné kopie. Pokud ve složce hry najde jinou verzi mapy, ponechá ji beze změny a test zastaví. Při běžném sestavení zůstává existující instalace nedotčená.
