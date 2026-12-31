# Databáze nástrojů, záznam a náhled MIPEC

## Zadání nástroje

V kartě **Přímé řízení MIPEC** v části **Databáze nástrojů** zvolte **Přidat**. Před úpravou databáze nebo importem ukončete případné připojení ke stroji nebo k simulátoru. Desetinné hodnoty zadávejte v milimetrech s čárkou nebo tečkou.

| Pole | Co zadat | Příklad |
| --- | --- | --- |
| Číslo nástroje | Jedinečné celé číslo od 1 do 999. Rozhraní ho zobrazuje s předponou `T`. Do pole pište pouze číslo. | `7` se zobrazí jako `T7` |
| Název | Povinné označení, podle kterého nástroj poznáte v seznamu. Nejvýše 120 znaků. | `Vrták PCB 0,80 mm` |
| Typ nástroje | Vyberte **Vrták**, **Fréza**, **Gravírovací hrot** nebo **Jiný nástroj**. Vlastní označení do 80 znaků lze zadat přímo do pole. | `Vrták` |
| Průměr | Kladný průměr řezné části. Podle této hodnoty se v náhledu hledá shoda s průměrem otvoru z Excellonu. | `0,80` mm |
| Délka | Kladná délka nástroje. Při evidenci používejte stejný bod měření pro všechny nástroje. | `30,00` mm |
| Délková korekce | Evidovaná korekce v milimetrech. Lze zadat nulu, kladnou i zápornou hodnotu. Pokud korekci zatím nemáte změřenou, ponechte výchozí nulu. | `0` mm |
| Poznámka | Nepovinný text, nejvýše 1 000 znaků. Lze zapsat například materiál nebo označení nástroje od výrobce. | `Karbid, pro průchozí otvory` |
| Pozice zásobníku | Číslo od 1 do 12. Pro nástroj bez přiřazení zvolte `—`. Jednu pozici lze přiřadit pouze jednomu nástroji. | `3` |

U tohoto příkladu má nástroj číslo `T7` a přiřazenou pozici `3`. Pozici vyberete kliknutím na očíslované kolečko. Výplň kolečka označuje obsazenost. Pod kolečkem je číslo přiřazeného nástroje a značka typu podle legendy. Modrá označuje vrták, fialová frézu, oranžová gravírovací hrot a šedá ostatní typy. Při přesunu do simulovaného vřetena se pozice zobrazí jako prázdná a přiřazení `T7` zůstane. Bez dat o obsazenosti používá aplikace stav **neznámá**.

Tlačítko **Import nástrojů** otevře výběr souboru JSON s databází Gerber Panelizeru. Import nahradí celou databázi, proto si původní seznam v případě potřeby uložte přes **Exportovat nástroje**. Náhled ověřuje průměr a přiřazení pozice. Volný text v poli Typ sám neurčuje použití nástroje a uložená délka ani korekce se v aktuálním živém režimu neposílají stroji.

## Příprava skutečného stroje MIPEC

V kartě **Přímé řízení MIPEC** vypněte simulátor, vyberte port COM a navázejte spojení. Panelizer hledá známou identifikační odpověď na příkaz 0x0A při 1 250 000 a 115 200 Bd a potom průběžně čte páry stavových odpovědí 0x28. Surové XYZ jsou hodnoty řadiče bez převodu na milimetry. Pojezdy, referování, příkazy vřetena a kleštiny, výměna nástroje, výroba i softwarový STOP zůstávají pro živé připojení zablokované.

Tlačítko **Diagnostika → Načíst údaje řadiče** přečte hodnotu spínačů příkazem 0x29, otáčky příkazem 0x83 a konfiguraci os X/Y/Z a číslo nakonfigurovaného vstupu tlaku příkazem 0x32. Číslo vstupu slouží v této verzi k diagnostice. Přiřazení bitů spínačům a význam všech vstupů a výstupů se dál ověřují. Živé dotazy běží ve stejné sériové relaci za sebou. Při chybě čtení relace skončí a údaje připravenosti se zneplatní.

Okno **Diagnostika** zobrazuje odeslané a přijaté bajty a údaje o neúplných nebo neočekávaných odpovědích. Stejné bajty najdete pod značkou MIPEC v `gerber-panelizer.log` a jeho předchozí rotované verzi. Log se ukládá vedle programu, pokud tam má zápis, jinak do `%LOCALAPPDATA%\GerberPanelizer\logs`. Záznam obsahuje čas UTC a společný identifikátor relace. Export z okna dál vynechává surová data.

MIPEC nevrací fyzickou přítomnost nástroje ve vřetenu ani stav kleštiny. Panelizer tyto stavy nenačítá a nenabízí jejich potvrzování. Otevření a zavření jsou pouze povely, které zůstávají v aktuálním živém připojení nedostupné; virtuální stavy se zobrazují pouze v připojeném simulátoru.

V **Kalibraci zásobníku** můžete zadat strojní X, Y, Z převzetí a Z odložení pro každou z 12 stanic v milimetrech podle měření nebo zobrazení v TrackMakeru. Celý řádek může zůstat prázdný. Panelizer odmítne neúplné a nečíselné souřadnice nebo dvě stanice se stejnou polohou XY. Kalibrace se ukládá do samostatného souboru `%LOCALAPPDATA%\GerberPanelizer\mipec-rack-calibration.json`. Automatické načtení živých souřadnic ze stroje vyžaduje ověření měřítka, znamének os a počátku.

## Pasivní záznam TrackMakeru

Pro USB připojení je připraven skript `tools/Capture-MipecTrackMaker.ps1`. Potřebuje Wireshark s USBPcap a přístup k USB záznamu. Skript spouští pouze `dumpcap` na zvoleném USBPcap rozhraní. Stavové dotazy během záznamu odesílá TrackMaker. Před záznamem odpojte Panelizer od COM, aby port mohl používat TrackMaker.

1. Pomocí `pwsh -File .\tools\Capture-MipecTrackMaker.ps1 -List` zjistěte číslo USBPcap rozhraní, pod kterým je připojený řadič MIPEC.
2. Spusťte krátký záznam, například `pwsh -File .\tools\Capture-MipecTrackMaker.ps1 -Interface 1 -Operation status -Seconds 30 -OutputDirectory C:\MIPEC\captures`. Číslo rozhraní a složku upravte podle počítače.
3. První soubor pořiďte při připojení a v klidu. Další záznamy oddělte podle operací, které běžně obsluhujete v TrackMakeru. Skript podporuje štítky `reference`, `jog-stop`, `collet`, `pickup-return` a `spindle`. K souboru připojte stručný popis akce, viditelné reakce stroje a případné chyby. Zaznamenávejte pouze úkony, které máte na stroji bezpečně ověřené.
4. Uchovejte původní `.pcapng` včetně USB paketů a jejich časů. Záznam sběrnice může obsahovat provoz dalších zařízení na stejném řadiči USB. Při další analýze nejprve vyberte přenosy MIPEC podle jeho adresy a endpointů. USB přenos může obsahovat část sériové zprávy nebo více zpráv. Přehrávač Panelizeru používá až rozdělené zprávy v JSON Lines podle následující části.


## Přehrávání pasivního záznamu

Na kartě **Přímé řízení MIPEC** otevřete **Diagnostika**. Přehrávač pracuje s připraveným souborem JSON Lines v UTF-8. Každý řádek popisuje celý rámec TX, celou odpověď RX nebo přerušení. Pole `ms` obsahuje nezáporný celočíselný čas v milisekundách od začátku záznamu. Časy musí být vzestupné nebo shodné. Pole `hex` obsahuje dvojice šestnáctkových číslic, případně oddělené mezerou. U TX lze volitelným booleanem `selector` určit, zda za příkazem následuje selektor. Pro doložené typy `0x32` a `0x3C` se selektor předpokládá. Tvar neznámých příkazů se neodhaduje.

```jsonl
{"ms":0,"direction":"TX","hex":"53594E0128"}
{"ms":15,"direction":"RX","hex":"0000000000000000000000000000000000000000000000000000000000070000000000000004000000000000000000000000000000"}
{"ms":30,"direction":"TX","hex":"53594E0128"}
{"ms":45,"direction":"RX","hex":"0000000000000000000000000000000000000000000000000000000000070000000000000004000000000000000000000000000000"}
{"ms":100,"direction":"GAP"}
```

Ukázka používá umělá data a po druhé odpovědi zobrazí stav Připraveno s indexem vektoru 7. Při zpracování prvního vzorku se čeká na druhý. Dvojice se přijme až po shodě bajtů payloadu `+0x24`, `+0x2C`, `+0x2D` a `+0x2E`. Index na `+0x1C` a stav na `+0x24` se čtou z druhého vzorku. Vedoucí bajt zůstává bez přisouzeného významu. Nesouvisející rámce se zobrazují jako surové bajty a přerušení zahazuje rozpracovanou dvojici i zobrazený stav.

Přehrávání lze pozastavit, krokovat, vrátit na začátek nebo přerušit. Výběrem řádku se zobrazí surové bajty. Diagnostika průběžně zaznamenává změny živého stavu, krytu a bitmapy výstupů, konec spojení, přechody simulátoru a důvody blokování. Export obsahuje relativní časy, zdroj či směr, kód příkazu, délku, událost, stav, index vektoru a dekódovaný kryt a výstupy 1 a 2. Surová data, vedoucí bajty, selektory a názvy souborů zůstávají mimo export. Záznam může mít nejvýše 8 MiB a 12 000 položek. Zachycení komunikace a rozdělení sériového toku na zprávy probíhá mimo Panelizer.

Z konzistentní dvojice stavových odpovědí `0x28` ukazuje Panelizer otevřený kryt, pokud je bajt payloadu `+0x2E` roven `1`. Ostatní hodnoty zobrazí jako nepotvrzený stav krytu. Po odpojení nebo chybě čtení se aktuální živý vzorek smaže. V diagnostice se zobrazují bity 0 a 1 z bajtu `+0x2C` jako výstupy 1 a 2. Stav řadiče v klidu sám nepotvrzuje referování.

Tlačítka **Referovat Z** a **Referovat všechny osy** jsou aktivní v simulátoru. Referování Z posouvá pouze Z na simulovanou strojní nulu a zachová polohu i pracovní nulu X/Y. Samo nepotvrdí referování všech os. Společná simulace postupně přejde k nule všech os a zobrazí výsledek. Zobrazený pohyb je vizualizace bez určení skutečného pořadí os MIPEC. Otevření krytu, nedostatek vzduchu, ztráta reference, nouzový stav, STOP nebo odpojení simulované referování přeruší.

## Nastavení výrobní úlohy

Tlačítko **Nastavení výrobní úlohy** načte desky umístěné celé v pracovní ploše podle pravidel výrobního exportu. Přehled odděluje izolaci horní a spodní mědi, vrtání podle průměrů a frézování obrysu. Uvádí rozsah souřadnic v panelu po aplikaci posunu, rotace a zrcadlení. Rozsah vychází ze zdrojových bodů a nezahrnuje poloměr nástroje ani kompenzaci dráhy. Odhad vrtání používá tři logické pohyby na otvor, tedy přesun, zanoření a vytažení.

Ve sloupci **Číslo nástroje** vyberte nástroj nebo možnost **Vynechat** pro každý řádek zvlášť. Horní a spodní měď mají vlastní výběr, stejně jako obrys a každá skupina otvorů. U vrtání je výchozí volba **Automaticky podle průměru**, která hledá shodu do 0,001 mm. Výběrem konkrétního nástroje můžete například použít stejný vrták pro otvory 0,8 a 1,0 mm. Náhled zachová jmenovité průměry z Excellonu a u rozdílné volby zobrazí upozornění.

Přehled označuje chybějící, nepřiřazené nebo více možných nástrojů a přepočítá sled použitých nástrojů. Soubory s oblouky v Gerberu nebo drážkami v Excellonu vynechává a započítá upozornění. Přehled neposílá krokové kódy MIPEC. Parametry pro připravovanou simulaci se berou ze samostatného profilu Stroj MIPEC a zobrazují se v souhrnu dialogu.

Nejdříve výslovně připojte simulátor v přímém řízení MIPEC. Bez připojení dialog ukáže výzvu a skryje spuštění; při připojení fyzického stroje ukáže neaktivní Spustit výrobu s vysvětlením omezení na čtení. Až bude mít každá zahrnutá operace nástroj s pozicí v zásobníku, stiskněte **Spustit simulaci výroby**. Výběr musí obsahovat alespoň jednu operaci. Můžete například vyvrtat otvory a vynechat obrys. Aplikace se přepne na kartu **Panel** a přehraje pouze zahrnuté operace. Ukazatel uvádí aktuální nástroj, operaci, souřadnice XYZ, uběhnutý čas ve formátu `hh:mm:ss` a procenta průběhu. Čas zahrnuje pauzu stejně jako u Wegstr. Simulaci lze přímo v panelu pozastavit, obnovit nebo zastavit. Menší interval kroku simulace v **Nastavení → Stroj MIPEC** zrychlí další běh.

## Podložka MIPEC

Pevná předvolba **MIPEC 4MILL300ATC** odpovídá podložce 220 × 150 mm z dodaného výkresu. Dva upínací kolíky Ø4 mm leží na střednici Y = 75 mm, 210 mm od sebe. Středy jsou při souměrném uložení na X = 5 a 215 mm. Na panelu jsou obě oblasti označené červenými kroužky s křížem. Automatické i ruční rozmístění posuzuje obdélník zakrývající desku a export odmítne existující rozmístění zasahující do kolíku. V nastavení jsou vedle MIPEC dostupné také pevná předvolba Wegstr 140 × 200 mm a uživatelské předvolby. [Rozměry pracovní plochy Wegstr](https://wegstr.com/cs/products/cnc-wegstr-dark)

## Ruční pohyb v simulátoru

Krátký stisk směrového tlačítka posune osu o zvolený krok. Držení opakuje krok do uvolnění tlačítka nebo do dosažení povoleného rozsahu. **Návrat na nulu** zvedne Z nad pracovní nulu, plynule přesune X a Y k pracovní nule a nakonec spustí Z. Souřadnice se při tom průběžně mění. **STOP**, odpojení nebo simulovaná porucha návrat přeruší.

**Promazat ložiska vřetena** spustí po potvrzení devítietapovou simulaci podle postupu níže. Již vložený nástroj nevyžaduje další potvrzení přítomnosti.

Ruční **Zapnout vřeteno** při prázdné simulované kleštině nabídne převzetí prvního dostupného nástroje. Vřeteno se zapne až po potvrzeném převzetí a zavření kleštiny. Prázdný zásobník nebo odmítnutí ponechá vřeteno vypnuté. Simulace výrobní úlohy používá nástroj přiřazený právě přehrávané operaci. Před výměnou vřeteno vypne a pokračuje až po vložení správného nástroje.

Při simulaci výrobní úlohy je pod panelem očíslovaný virtuální zásobník. Převzetí nástroje probíhá přejezdem nad pozici s vypnutým vřetenem, otevřením kleštiny, sjezdem, upnutím a zdvihem. Pokud sousední operace používají stejný nástroj, simulace ho ponechá v kleštině. Při výměně i po poslední operaci vypne vřeteno, přejede k přiřazené pozici, sjede a uvolní nástroj. Před přejezdem na další pozici zvedne Z. Průběh ukáže 100 % po vrácení posledního nástroje, zdvihu a zavření prázdné kleštiny. Znázorněné souřadnice zásobníku slouží pouze k animaci.

## MIPEC: připojení a nastavení výrobní úlohy

V **Přímém řízení MIPEC** zvolte fyzický stroj nebo zaškrtněte **Simulátor** a stiskněte **Připojit**. Zaškrtnutí simulátoru samo spojení nenaváže. **Nastavení výrobní úlohy** lze otevřít i bez připojení a přiřadit nástroje nebo vynechat jednotlivé operace. Bez připojení je tlačítko spuštění skryté a dialog vyzve k připojení stroje nebo simulace. Příprava ani spuštění úlohy automaticky nezmění režim a nepřipojí simulátor.

S připojeným simulátorem se zobrazí **Spustit simulaci výroby**. Musí být zahrnuta alespoň jedna operace a každá zahrnutá operace musí mít nástroj s přiřazenou pozicí v zásobníku. S fyzickým strojem se zobrazí **Spustit výrobu**; ve verzi 0.3.22 je toto tlačítko neaktivní, protože živé připojení zatím umožňuje pouze čtení diagnostiky. Změna nebo ztráta připojení se promítne také do otevřeného dialogu a opět se kontroluje při spuštění.

MIPEC neposkytuje fyzickou zpětnou vazbu o nástroji ve vřetenu ani o otevření nebo zavření kleštiny. Panelizer tyto stavy ze stroje nenačítá ani je neodvozuje ze stavových bitů. Dřívější potvrzování upnutého nástroje bylo odstraněno. Otevření a zavření představují pouze povely; fyzické povely zůstávají v této verzi nedostupné. Virtuální stavy kleštiny a nástroje patří pouze připojenému simulátoru.

Diagnostika živé relace a simulátoru uvádí místní datum a čas ve formátu `yyyy-MM-dd HH:mm:ss.fff zzz`, včetně milisekund a časového posunu vůči UTC. Čas události se zachová při opětovném otevření okna i při exportu. Přehrávání starších JSON Lines obsahuje pouze čas od začátku záznamu, proto se zobrazuje jako `d.hh:mm:ss.fff` bez doplnění neznámého data. Souborový log používá UTC.

## Profil MIPEC

Karta **Stroj MIPEC** uchovává samostatné hodnoty, které nemění profil Wegstr. Uložení i import a export nastavení zahrnují oba profily. Parametry se použijí při další přípravě simulace; již spuštěná úloha má vlastní kopii nastavení.

| Pole | Význam | Výchozí hodnota |
| --- | --- | --- |
| Tloušťka materiálu | Informace o materiálu; sama nepřepočítává hloubky | 1,5 mm |
| Bezpečné Z | Výška přejezdů nad povrchem | 2 mm |
| Hloubka izolace | Cílové Z izolace mědi | -0,15 mm |
| Odsazení středu nástroje | Odstup izolační dráhy od mědi | 0,1 mm |
| Hloubka obrysu | Cílové Z vyříznutí desky | -1,6 mm |
| Hloubka vrtání | Cílové Z vrtání | -1,6 mm |
| Frézovací posuv | Posuv izolace a obrysu | 1800 mm/min |
| Posuv do materiálu | Svislý pracovní posuv | 1320 mm/min |

Hloubky jsou záporné absolutní souřadnice vůči povrchu `Z = 0`. Tloušťka, bezpečné Z, odsazení a posuvy musí být kladná konečná čísla. Výchozí posuvy zachovávají rychlost dřívější vizualizace a nejsou doporučením pro fyzický stroj. Průměr pro kompenzaci obrysu vychází z nástroje přiřazeného konkrétní operaci v knihovně. Souhrn v **Nastavení výrobní úlohy** uvádí materiál, bezpečné Z a všechny tři hloubky. Simulace používá zadané hloubky, odsazení a posuvy.

Karta obsahuje také volbu simulátoru pro příští připojení, interval simulace a krok ručního pohybu. Volba simulátoru nenavazuje spojení. Interval simulace mění rychlost přehrávání a je nezávislý na posuvech v mm/min.

## Nástroje, diagnostika a výchozí kalibrace od 0.3.21

**Nastavení výrobní úlohy** nabízí u vrtání pouze vrtáky, u obrysu pouze frézy a u izolace horní i spodní mědi frézy nebo gravírovací hroty. Vlastní neznámý typ není možné použít pro tyto operace; v knihovně vyberte odpovídající standardní typ. Stejná kontrola platí pro automatické přiřazení a sestavení drah. Vrták lze stále ručně přiřadit jinému průměru otvoru s upozorněním, ale nelze ho přiřadit k frézování.

Tlačítko **Diagnostika** otevře jednu tabulku s aktuálním stavem spojení, řadiče, krytu, vzduchu a reference, událostmi a komunikací. **Načíst údaje řadiče** je uvnitř tohoto okna a jednorázově přečte podporované diagnostické údaje připojeného fyzického řadiče. Výsledky se zobrazí ve stejné tabulce ve sloupci Hodnota. V simulátoru jsou v tomto okně také tlačítka simulovaných poruch. Přehrávání uloženého záznamu, prohlížení surových bajtů a export zůstávají dostupné. Fyzický stav nástroje ani kleštiny aplikace nezjišťuje a hlavní karta o chybějící zpětné vazbě nevypisuje další text.

Ukazatel režimu ručního pohybu je u obou strojů na stejném místě vpravo u nadpisu ručního ovládání. Wegstr uvádí souvislý pohyb s procentem rychlosti nebo krokování; MIPEC uvádí krokový ruční pohyb s vybraným krokem v mm. Tlačítko přepnutí pracovních a strojních souřadnic je samostatné.

Pokud ještě neexistuje uložená kalibrace zásobníku, editor vyplní všech 12 pozic z doložené kalibrace TrackMakeru. Jde o převod uložených tisícin mm, nikoliv nový výpočet rozteče. Existující uživatelskou kalibraci načte beze změny. Tlačítko **Obnovit výchozí hodnoty** doplní všechny výchozí řádky v editoru; na disk se změny zapíší až po **Uložit**. Příkazy fyzického pohybu zůstávají nedostupné.

| Pozice | X (mm) | Y (mm) | Z převzetí (mm) | Z odložení (mm) |
| --- | --- | --- | --- | --- |
| 1 | 5.968 | 3.114 | 46.300 | 42.000 |
| 2 | 25.976 | 3.122 | 46.300 | 42.000 |
| 3 | 45.985 | 3.131 | 46.300 | 42.000 |
| 4 | 65.994 | 3.139 | 46.300 | 42.000 |
| 5 | 86.003 | 3.148 | 46.300 | 42.000 |
| 6 | 106.012 | 3.157 | 46.300 | 42.000 |
| 7 | 126.021 | 3.165 | 46.300 | 42.000 |
| 8 | 146.030 | 3.174 | 46.300 | 42.000 |
| 9 | 166.039 | 3.183 | 46.300 | 42.000 |
| 10 | 186.048 | 3.191 | 46.300 | 42.000 |
| 11 | 206.057 | 3.200 | 46.300 | 42.000 |
| 12 | 226.066 | 3.208 | 46.300 | 42.000 |

## Novinky v nabídce aktualizace

Od 0.3.21 nabídka dostupné aktualizace zobrazuje také text změn načtený z příslušného GitHub Release. Text lze označit, kopírovat a posouvat a okno lze zvětšit. Zůstává v jazyce autora vydání. Pokud poznámky chybí, zobrazí se příslušná zpráva. Zobrazení poznámek nespouští HTML ani skripty a funguje i u vydání bez Setup EXE. Tlačítka pro stažení, stažení s instalací nebo otevření stránky vydání zůstávají podle dostupných souborů.

## Vřeteno, mazání a ruční návrat nástroje od 0.3.22

Karty **Vřeteno** a **Kleština a nástroj** mají shodně vysoký nadpis a stavový řádek, takže odpovídající tlačítka zůstávají ve stejné výšce i bez připojení. Připojený simulátor uvádí u vřetena **Zapnuto / Vypnuto** a u kleštiny **Otevřená / Zavřená**. Zobrazené stavy patří simulátoru; fyzické povely a snímání kleštiny či nástroje tím nevznikají.

**Promazat ložiska vřetena** používá již evidovaný vložený nástroj a znovu se neptá na jeho přítomnost. Potvrzuje se pouze spuštění sekvence. Pokud je simulovaná kleština prázdná, aplikace nejprve nabídne převzetí dostupného nástroje. Sekvence přehrává devět doložených etap TrackMakeru, nominálně celkem 110 sekund. Procenta vyjadřují simulovaný požadavek vůči maximálním otáčkám, nikoliv naměřené fyzické RPM.

| Etapa | Otáčky (%) | Doba (s) |
| --- | --- | --- |
| 1 | 25 | 10 |
| 2 | 40 | 10 |
| 3 | 60 | 20 |
| 4 | 0 – pauza | 10 |
| 5 | 40 | 10 |
| 6 | 60 | 10 |
| 7 | 0 – pauza | 10 |
| 8 | 60 | 10 |
| 9 | 80 | 20 |

Pod tlačítkem je vidět etapa, běh nebo pauza vřetena, procento otáček, zbývající čas etapy a celé sekvence a průběh. Odpočet používá skutečně uplynulý čas, takže zpožděný překreslovací krok sekvenci neprodlužuje. Během pauz zůstávají pohyb a manipulace s nástrojem zablokované. STOP, vypnutí vřetena, odpojení nebo simulovaná porucha sekvenci ukončí bez automatického pokračování. Po dokončení se vřeteno vypne a nástroj zůstane vložený.

**Uvolnit nástroj** v simulátoru samo otevře kleštinu a vyjme nástroj bez pohybu XYZ; jeho přiřazená pozice v zásobníku zůstane prázdná. Pro ruční vrácení vyberte původní pozici a použijte **Ručně vložit do pozice**. Po potvrzení se obnoví obsazenost pouze této přiřazené pozice. Souřadnice ani stav kleštiny se nezmění. Ruční vložení nelze potvrdit do jiné nebo již obsazené pozice ani pro nástroj stále držený ve vřetenu. Před dalším automatickým převzetím zavřete kleštinu tlačítkem **Zavřít**. Tato evidence je dostupná jen v připojeném simulátoru.
