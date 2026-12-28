# Záznam a náhled MIPEC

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

Pro izolaci mědi a obrys vyberte nástroje z databáze. Pro vrtání se posuzuje shoda průměru do 0,001 mm a přiřazená pozice v zásobníku. Přehled označuje chybějící, nepřiřazené nebo více možných nástrojů. Typ a použitelnost navrženého vrtáku ověřte v databázi. Přehled zobrazuje sled vybraných nástrojů a počet varování ze zdrojové geometrie. Soubory s oblouky v Gerberu nebo drážkami v Excellonu vynechává a započítá upozornění. Krokové kódy MIPEC, kompenzované dráhy a skutečné parametry obrábění nejsou součástí tohoto výstupu.
