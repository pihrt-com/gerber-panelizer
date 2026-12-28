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

## Přehrávání pasivního záznamu

Na kartě **Přímé řízení MIPEC** otevřete **Diagnostika MIPEC**. Přehrávač pracuje s připraveným souborem JSON Lines v UTF-8. Každý řádek popisuje celý rámec TX, celou odpověď RX nebo přerušení. Pole `ms` obsahuje nezáporný celočíselný čas v milisekundách od začátku záznamu. Časy musí být vzestupné nebo shodné. Pole `hex` obsahuje dvojice šestnáctkových číslic, případně oddělené mezerou. U TX lze volitelným booleanem `selector` určit, zda za příkazem následuje selektor. Pro doložené typy `0x32` a `0x3C` se selektor předpokládá. Tvar neznámých příkazů se neodhaduje.

```jsonl
{"ms":0,"direction":"TX","hex":"53594E0128"}
{"ms":15,"direction":"RX","hex":"0000000000000000000000000000000000000000000000000000000000070000000000000004000000000000000000000000000000"}
{"ms":30,"direction":"TX","hex":"53594E0128"}
{"ms":45,"direction":"RX","hex":"0000000000000000000000000000000000000000000000000000000000070000000000000004000000000000000000000000000000"}
{"ms":100,"direction":"GAP"}
```

Ukázka používá umělá data a po druhé odpovědi zobrazí stav Připraveno s indexem vektoru 7. Při zpracování prvního vzorku se čeká na druhý. Dvojice se přijme až po shodě bajtů payloadu `+0x24`, `+0x2C`, `+0x2D` a `+0x2E`. Index na `+0x1C` a stav na `+0x24` se čtou z druhého vzorku. Vedoucí bajt zůstává bez přisouzeného významu. Nesouvisející rámce se zobrazují jako surové bajty a přerušení zahazuje rozpracovanou dvojici i zobrazený stav.

Přehrávání lze pozastavit, krokovat, vrátit na začátek nebo přerušit. Výběrem řádku se zobrazí surové bajty. Diagnostika uvádí také stavové přechody simulátoru a důvody blokování. Export diagnostiky obsahuje relativní časy, směr, kód příkazu, délku, událost, stav a index vektoru. Surová data, vedoucí bajty, selektory a názvy souborů zůstávají mimo export. Záznam může mít nejvýše 8 MiB a 12 000 položek. Zachycení komunikace a rozdělení sériového toku na zprávy probíhá mimo Panelizer.

## Náhled výrobní úlohy

Tlačítko **Náhled výrobní úlohy** načte desky umístěné celé v pracovní ploše podle pravidel výrobního exportu. Přehled odděluje izolaci horní a spodní mědi, vrtání podle průměrů a frézování obrysu. Uvádí rozsah souřadnic v panelu po aplikaci posunu, rotace a zrcadlení. Rozsah vychází ze zdrojových bodů a nezahrnuje poloměr nástroje ani kompenzaci dráhy. Odhad vrtání používá tři logické pohyby na otvor, tedy přesun, zanoření a vytažení.

Ve sloupci **Číslo nástroje** vyberte nástroj pro každý řádek zvlášť. Horní a spodní měď mají vlastní výběr, stejně jako obrys a každá skupina otvorů. U vrtání je výchozí volba **Automaticky podle průměru**, která hledá shodu do 0,001 mm. Výběrem konkrétního nástroje můžete například použít stejný vrták pro otvory 0,8 a 1,0 mm. Náhled zachová jmenovité průměry z Excellonu a u rozdílné volby zobrazí upozornění. Typ a použitelnost zvoleného vrtáku ověřte v databázi. Volba `—` odebere nástroj z daného řádku.

Přehled označuje chybějící, nepřiřazené nebo více možných nástrojů a přepočítá sled použitých nástrojů. Soubory s oblouky v Gerberu nebo drážkami v Excellonu vynechává a započítá upozornění. Krokové kódy MIPEC, kompenzované dráhy a skutečné parametry obrábění nejsou součástí tohoto výstupu.

Až bude mít každý řádek vybraný nástroj s pozicí v zásobníku, stiskněte **Spustit simulaci výroby**. Aplikace se přepne na kartu **Panel** a zobrazí pohyb virtuálního nástroje po otvorech, izolačních drahách a obrysech. Ukazatel uvádí aktuální nástroj, operaci, souřadnice XYZ, uběhnutý čas ve formátu `hh:mm:ss` a procenta průběhu. Čas zahrnuje pauzu stejně jako u Wegstr. Simulaci lze přímo v panelu pozastavit, obnovit nebo zastavit. Menší interval kroku simulace v **Nastavení → Stroj MIPEC** zrychlí další běh. Simulace používá virtuální hloubky a rychlosti pro kontrolu pořadí a pohybu v náhledu.

## Ruční pohyb v simulátoru

Krátký stisk směrového tlačítka posune osu o zvolený krok. Držení opakuje krok do uvolnění tlačítka nebo do dosažení povoleného rozsahu. **Návrat na nulu** zvedne Z nad pracovní nulu, plynule přesune X a Y k pracovní nule a nakonec spustí Z. Souřadnice se při tom průběžně mění. **STOP**, odpojení nebo simulovaná porucha návrat přeruší.
