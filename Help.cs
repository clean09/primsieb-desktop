namespace PrimSieb;

/// <summary>Einfache Erklärungen für die „?“-Knöpfe.</summary>
public static class Help
{
    public static readonly Dictionary<string, (string title, string[] text)> Topics = new()
    {
        ["pi"] = ("π – die Kreiszahl", new[]
        {
            "π (Pi) ist das Verhältnis von Umfang zu Durchmesser eines Kreises: 3,14159… Die Nachkommastellen hören nie auf und wiederholen sich nie.",
            "Warum so viele Stellen? Für Technik reichen ~40 Stellen – selbst für das ganze Universum. Viele Stellen sind ein Härtetest für Rechner: Schon ein einziger Rechenfehler macht alle folgenden Stellen falsch. Der Weltrekord liegt bei über 200 Billionen Stellen.",
            "Wie? Mit der Chudnovsky-Formel: Jeder Summand bringt etwa 14 neue richtige Stellen. Die riesigen Zahlen werden mit einer Zahlentheoretischen Transformation (NTT) multipliziert – das gleiche Prinzip wie beim Weltrekord-Programm y-cruncher.",
            "Das Bild „π-Spaziergang“: Jede Ziffer gibt eine Richtung vor (0 = rechts, 5 = links, …). Weil die Ziffern wie zufällig verteilt sind, entsteht ein Zufallsweg.",
        }),
        ["fib"] = ("Fibonacci-Folge", new[]
        {
            "0, 1, 1, 2, 3, 5, 8, 13, 21, … – jede Zahl ist die Summe der beiden vorigen. Die Folge wächst immer schneller: Jede Zahl ist etwa 1,618-mal so groß wie die vorige (der „goldene Schnitt“ φ).",
            "F(100 Millionen) hat fast 21 Millionen Stellen – als Buch wären das über 5.000 Seiten. Berechnet wird sie mit einem Trick („Fast Doubling“), der aus F(k) direkt F(2k) macht – statt 100 Millionen Schritten reichen 27.",
            "Fibonacci-Primzahlen: Manche Fibonacci-Zahlen sind Primzahlen (2, 3, 5, 13, 89, 233, …). Man kennt nur gut 50 davon und weiß nicht, ob es unendlich viele gibt.",
            "Die Sonnenblume: Pflanzen setzen ihre Samen oft im „goldenen Winkel“ von 137,5°. Dadurch entstehen Spiralen, deren Anzahl fast immer Fibonacci-Zahlen sind (21, 34, 55, 89).",
        }),
        ["nbody"] = ("N-Körper-Simulation", new[]
        {
            "Jeder Stern zieht jeden anderen Stern an – nach Newtons Gravitationsgesetz. Bei 32.768 Sternen sind das über eine Milliarde Kräfte, die in jedem einzelnen Zeitschritt berechnet werden müssen.",
            "So entstehen Galaxien, Sternhaufen und Kollisionen. Auch unsere Milchstraße wird in etwa 4 Milliarden Jahren mit der Andromeda-Galaxie zusammenstoßen – ungefähr so wie hier.",
            "Die Grafikkarte ist dafür ideal: Tausende Rechenkerne berechnen gleichzeitig. Die Leistung wird in GFLOPS angegeben – Milliarden Rechenoperationen pro Sekunde.",
            "Steuerung: links ziehen = drehen, Mausrad gedrückt halten = umschauen, rechts ziehen = verschieben, Mausrad = zoomen, W/A/S/D oder Pfeiltasten = fliegen, Q/E = runter/hoch, Shift = schneller, Doppelklick = zurück.",
        }),
        ["collatz"] = ("Collatz-Vermutung", new[]
        {
            "Nimm irgendeine Zahl. Ist sie gerade, halbiere sie. Ist sie ungerade, nimm sie mal 3 und zähle 1 dazu. Wiederhole das.",
            "Beispiel 6: 6 → 3 → 10 → 5 → 16 → 8 → 4 → 2 → 1. Egal womit man anfängt, man landet anscheinend immer bei 1.",
            "Das ist seit 1937 unbewiesen! Mit Computern wurde es für alle Zahlen bis etwa 2,95 Trillionen geprüft. Hier prüft deine Hardware selbst Milliarden Zahlen und sucht die Startwerte mit den längsten Wegen.",
            "Das obere Bild macht aus jeder Folge einen Ast der „Collatz-Koralle“ (gerade → Knick nach links, ungerade → nach rechts) – während der Rechnung wachsen Äste aus dem gerade geprüften Bereich dazu. Daneben fliegt der aktuelle Rekordhalter seinen Weg bis zur 1.",
        }),
        ["bh"] = ("Singularität – Schwarzes Loch", new[]
        {
            "Ein Schwarzes Loch ist so schwer, dass nicht einmal Licht entkommt. Die Grenze heißt Ereignishorizont – hier der schwarze Schatten.",
            "Es krümmt den Raum: Licht läuft nicht geradeaus, sondern um das Loch herum. Deshalb sieht man die Rückseite der leuchtenden Scheibe oben und unten über dem Schatten – das ist keine Spiegelung, sondern echtes, umgelenktes Licht. Genau so sieht Gargantua in „Interstellar“ aus, und so zeigt es auch das Foto des Event Horizon Telescope.",
            "Die Scheibe (Akkretionsscheibe) ist heißes Gas, das um das Loch kreist – hier als echtes Volumen mit Höhe, Wirbeln und Materiebahnen. Die Seite, die auf uns zukommt, ist heller und bläulicher (Doppler-Effekt), die andere dunkler und röter.",
            "Test starten: 75 Sekunden Kameraflug im Vollbild in sechs Kapiteln – Anflug, Umlaufbahn, mitten durch die Scheibe, das Loch beginnt zu rotieren (Kerr), Meteoriten und Jets, Rückzug durch den Asteroidengürtel. Am Ende gibt es Punkte: Ø Bilder pro Sekunde × 100.",
            "Grafikkarte voll im Einsatz: Die Shader-Kerne rechnen die gekrümmten Lichtstrahlen, die Raytracing-Kerne prüfen sie gegen 40.000 Asteroiden, und die KI-Kerne (Intel XMX, NVIDIA Tensor Cores) vergrößern das Bild mit einem neuronalen Netz, das auf Bildern dieses Renderers trainiert wurde. Der Stresstest regelt die Last so, dass die Karte nie wartet – ihre Auslastung speist das Loch, an der Grenze zünden die Jets.",
            "Erkunden: frei umschauen im Programmfenster. Laser: Die Maus wird zum Laser, dessen Licht von der Schwerkraft gebogen wird. Meteoriten: Ein Klick schießt einen Brocken auf einer echten Bahn durch die gekrümmte Raumzeit.",
            "Steuerung: ziehen = umschauen, Mausrad = zoomen, Doppelklick = zurück. Im Laser- und Meteor-Modus: rechte Maustaste zum Drehen. Im Test: Esc = abbrechen.",
        }),
        ["ai"] = ("KI-Leistung", new[]
        {
            "KI-Programme (ChatGPT, Bildgeneratoren, …) rechnen fast nur eine Sache: riesige Tabellen von Zahlen miteinander multiplizieren (Matrixmultiplikation).",
            "Moderne Grafikkarten haben dafür eigene Rechenwerke: XMX bei Intel, Tensor Cores bei NVIDIA, Matrix-Kerne bei AMD. Der Test misst, wie viele Billionen Rechenoperationen pro Sekunde (TFLOPS) sie schaffen – und vergleicht mit denselben Rechnungen ohne diese Spezialkerne.",
            "Bildgenerierung: Ein kleines neuronales Netz berechnet für jedes Pixel eine Farbe – das erzeugt fließende, abstrakte Kunst und nutzt genau diese KI-Rechenwerke.",
        }),
        ["prime"] = ("Primzahl-Benchmark", new[]
        {
            "Primzahlen sind Zahlen, die nur durch 1 und sich selbst teilbar sind: 2, 3, 5, 7, 11, 13, …",
            "Das „Sieb des Eratosthenes“ (über 2.000 Jahre alt) streicht alle Vielfachen von 2, 3, 5, … durch – übrig bleiben die Primzahlen. Hier siebt deine CPU und/oder Grafikkarte Billionen Zahlen.",
            "Punkte: Jede Sekunde kommen so viele Punkte dazu, wie Milliarden Zahlen geprüft wurden. Nach 3 Minuten ist das dein Ergebnis. Zur Kontrolle muss die Anzahl der Primzahlen bis 100 Millionen, 1 Milliarde usw. exakt stimmen.",
        }),
        ["disk"] = ("Datenträger – Teilchenbeschleuniger", new[]
        {
            "Gemessen wird, wie schnell deine SSD oder Festplatte Daten schreibt und liest – ähnlich wie CrystalDiskMark.",
            "Sequenziell (SEQ 1M): große Blöcke am Stück, z. B. beim Kopieren von Filmen. Zufällig (RND 4K): viele winzige Blöcke an zufälligen Stellen – wie beim Starten von Programmen oder Windows. Q = wie viele Anfragen gleichzeitig unterwegs sind.",
            "Die Anzeige ist ein Teilchenbeschleuniger: Jedes Teilchen ist ein Datenpaket – große Blöcke sind große Teilchen. Je schneller der Datenträger, desto schneller rasen die Teilchen im Ring; jeder Durchgang durch den Detektor gibt eine Kollision.",
            "Es wird eine Testdatei geschrieben, mit Prüfsummen kontrolliert und danach wieder gelöscht.",
        }),
        ["ram"] = ("Arbeitsspeicher", new[]
        {
            "Der Arbeitsspeicher (RAM) hält alles, woran der Prozessor gerade arbeitet. Hier wird gemessen, wie viele Gigabyte pro Sekunde er liefert, wie lange ein einzelner Zugriff dauert und ob er auch randvoll gepackt fehlerfrei bleibt.",
            "Bandbreite: Wie viele Gigabyte pro Sekunde zwischen Prozessor und Speicher fließen – beim Lesen, Schreiben und Kopieren. Je höher, desto mehr und desto schnellere Datenpakete laufen über den Bus.",
            "Latenz: Wie lange der Prozessor auf einen einzelnen Wert warten muss (in Nanosekunden). Ein einzelnes Paket läuft hin und zurück, das Oszilloskop unten zeigt die Zugriffe im Takt dieser Wartezeit.",
            "Dichte-Test: Der freie Speicher wird mit Mustern gefüllt und immer wieder geprüft. Jede Zelle im Feld ist ein 64-MiB-Block: bernstein = beschrieben, türkis = geprüft, rot = Fehler. Ein Fehler heißt: Der Speicher ist instabil (oft ein zu scharfes XMP/EXPO-Profil).",
        }),
        ["star"] = ("Sternenleben", new[]
        {
            "Hier siehst du das ganze Leben eines Sterns als 3D-Simulation, von der Gaswolke bis zum Ende. Du kannst die Szene frei drehen und heranzoomen. Die Masse des Sterns ist der entscheidende Faktor: Sie bestimmt fast alle Eigenschaften und wie lange er lebt.",
            "Was im Kern passiert, bestimmt das Äußere: Die Fusion von Wasserstoff, dann Helium, Kohlenstoff und weiter bis zu Silizium (das zu Eisen wird) legt Größe, Temperatur, Farbe und Helligkeit fest. In der Innenansicht siehst du die Schalen wie bei einer Zwiebel, jede Schicht in der Farbe ihres Elements.",
            "Mit den Reglern stellst du Masse, Metallizität, Rotation und einen Begleitstern ein. Metallarme Sterne sind heißer und blauer und verlieren weniger Masse durch Sternwinde. Ein naher Begleitstern zieht mit seiner Schwerkraft die äußere Hülle des Sterns ab.",
            "Nebel entstehen aus der Geschichte des Sterns: als Molekülwolke, die von heißen Nachbarsternen ausgehöhlt wird (die Säulen entstehen dabei von selbst), als planetarischer Nebel oder als Supernova-Überrest. Die Farben stammen von echten Spektrallinien: Wasserstoff rosa, Sauerstoff türkis, Schwefel rot.",
            "Im Feld „Nebelform“ kannst du eine Form von Hand wählen. „Neu würfeln“ ändert nur die zufälligen Details wie Neigung, Klumpen oder Filamente – der Stern selbst bleibt gleich. Merke dir die Zahl, um denselben Nebel später wiederzubekommen.",
            "Darstellung: „Echter Maßstab“ zeigt Größen ohne Stauchung – die Sonne wird zum Punkt, ein Überriese wirklich tausendmal größer. „Planetenbahnen“ legt Merkur bis Neptun im selben Maßstab um den Stern: So siehst du, was ein Riese verschlucken würde. „Nebel fließen“ lässt das Gas strömen, wirbeln und von den Säulen abdampfen. Die Nachbarsterne im Hintergrund stehen wirklich im Raum und verschieben sich, wenn die Kamera zurückfährt.",
            "Steuerung: ziehen = drehen, Mausrad = zoomen, Doppelklick = Ansicht zurücksetzen. Mit der Zeitleiste unten springst du zu jedem Zeitpunkt, der Regler „Abspieltempo“ macht es schneller oder langsamer.",
        }),
        ["solar"] = ("Sonnensystem", new[]
        {
            "Hier fliegst du durch unser Sonnensystem – in echtem Maßstab. Alle Größen und Abstände stimmen: Die Sonne ist 109-mal so breit wie die Erde, bis Neptun braucht das Licht 4 Stunden. Deshalb sieht man aus der Ferne fast nur Leere – die Markierungen und Bahnlinien helfen beim Finden.",
            "Die Bahnen sind echt: Die Planeten laufen auf Bahnen aus den Tabellen des Jet Propulsion Laboratory (JPL) der NASA, der Mond mit den wichtigsten Störungen durch die Sonne. Stellst du ein Datum ein, stehen alle Planeten dort, wo sie wirklich standen oder stehen werden – Sonnen- und Mondfinsternisse entstehen von selbst.",
            "Bei kleineren Monden, Asteroiden und Kometen stimmen Bahnform, Neigung und Umlaufzeit; wo genau sie auf ihrer Bahn stehen, ist teils nur ungefähr (in der Info steht dann „Bahnlage ungefähr“). Die ≈ 60 000 Punkte der Gürtel und Wolken sind eine Stichprobe mit den echten Eigenschaften: Lücken im Asteroidengürtel durch Jupiter, die Trojaner 60° vor und hinter Jupiter, das Dreieck der Hildas.",
            "Licht: Die Sonne ist die einzige Lichtquelle. Monde werfen Schatten auf ihre Planeten (Finsternisse), Saturns Ringe werfen Schatten auf Saturn und umgekehrt. Die Belichtung stellt sich automatisch auf dein Ziel ein, so wie eine Kamera – mit dem Regler „Belichtung“ siehst du z. B. die Sonnenkorona oder die Nachtseiten.",
            "Zeit: Unten läuft die Simulationszeit, zu Beginn in Echtzeit. Mit dem Zeitraffer vergehen bis zu 10 Jahre pro Sekunde, auch rückwärts. Ein Klick auf das Datum lässt dich ein eigenes eingeben (UTC). Unter „Ereignis wählen“ findest du Finsternisse, Kometen und Vorbeiflüge.",
            "Reisen: Klick wählt ein Objekt aus, Doppelklick (oder „Hinfliegen“) fliegt hin. Als „Reisetempo“ kannst du statt der schnellen Kamerafahrt echte Geschwindigkeiten wählen – mit Lichtgeschwindigkeit dauert der Weg zum Mars mehrere Minuten, zu Neptun Stunden.",
            "Missionen: Unter „Navigator → Missionen“ startest du echte Raumflüge – Apollo 11 und 13, Artemis I, Voyager 1 und 2, New Horizons, Cassini, Rosetta, Perseverance und James Webb. Der Autopilot stellt Zeitraffer und Kamera für jeden Abschnitt passend ein, rechts steht, was gerade passiert, unten springst du per Klick zu jedem Kapitel. Die Flugbahnen sind aus den echten Zeitpunkten berechnet: Zwischen Start, Vorbeiflügen und Ziel fliegt das Raumschiff auf genau der Kepler-Bahn, die in der vorgegebenen Zeit dorthin führt (Lambert-Problem) – die Knicke dazwischen sind Triebwerkszündungen oder Schwung-Manöver an Planeten.",
            "Mathematik: Der Reiter rechnet aus Ort und Geschwindigkeit des gewählten Körpers seine Bahn aus und zeigt die Gesetze dazu – Keplers drei Gesetze, die Vis-viva-Gleichung, Fluchtgeschwindigkeit, Hohmann-Transfer, synodische Periode, Hill-Sphäre – jeweils mit den aktuellen Zahlen eingesetzt. Die farbigen Flächen in der Zeichnung werden in gleichen Zeiten überstrichen (Flächensatz).",
            "Bilder der Missionen: Zu jedem Abschnitt einer Mission zeigt der Reiter „Mission“ eine Aufnahme. Das sind keine Fotos, sondern Bilder aus dieser Simulation – mit echter Bahn, echtem Sonnenstand und echtem Sternhimmel zum jeweiligen Zeitpunkt.",
            "Nachthimmel und Karten: Die Sterne stammen aus dem Yale Bright Star Catalogue (5. Ausgabe, ≈ 9 100 Sterne mit Ort, Helligkeit und Farbe; CDS V/50). Oberflächenkarten von Merkur, Venus, Erde, Mond, Mars, Jupiter, Saturn, Uranus und Neptun sowie das Milchstraßen-Panorama: Solar System Scope (solarsystemscope.com), nach Daten der NASA, Lizenz CC BY 4.0.",
            "Auf der Oberfläche stehen:Wähle einen Planeten oder Mond und klicke „Auf der Oberfläche stehen“. Du stehst dann dort, der Körper dreht sich mit dir. Ziehen = umschauen, Mausrad = Fernglas, Regler = Höhe über Grund (20 m bis 100 000 km). Klick auf ein anderes Objekt und „Hinsehen“ (oder Doppelklick) dreht den Blick dorthin. Atmosphären färben den Himmel: blau auf der Erde mit Abendrot, lachsfarben auf dem Mars, orange auf Titan und Venus, schwarz auf dem Mond.",
            "Steuerung: ziehen = um das Ziel kreisen, Mausrad oder +/− = zoomen (von wenigen Kilometern über der Oberfläche bis zu Lichtjahren), Pfeiltasten = drehen. Links unten zeigt ein Maßstab die Länge im Bild.",
        }),
        ["check"] = ("Systemcheck", new[]
        {
            "Der Systemcheck schaut sich deinen PC an wie ein Mechaniker: Er liest aus, was verbaut ist, belastet CPU und Grafikkarte kurz und vergleicht die Werte mit dem, was möglich wäre.",
            "Typische Funde: Arbeitsspeicher läuft ohne XMP/EXPO-Profil oder nur einkanalig, der Energiesparplan bremst, die CPU wird zu heiß und drosselt, bei Intel-Arc-Karten ist Resizable BAR aus, die Grafikkarte steckt im falschen Steckplatz, das Systemlaufwerk ist fast voll oder Programme im Hintergrund fressen Leistung.",
            "Grün = in Ordnung, blau = Information, orange = Hinweis mit Verbesserungsvorschlag, rot = echtes Problem. Zu jedem Hinweis steht, was du tun kannst – geändert wird von PrimSieb selbst nichts.",
            "Zum Schluss wird geprüft, ob CPU und GPU richtig rechnen (Primzahlen bis 10 Milliarden). Falsche Ergebnisse deuten auf instabile Übertaktung oder defekten Speicher hin.",
        }),
    };
}
