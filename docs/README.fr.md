<div align="center">

# ClipboardPal

**Un historique du presse-papiers qui ne gêne pas — pour Windows, macOS et Linux.**

Avalonia et .NET 10 · reconnaissance de texte hors ligne · un seul exécutable autonome

[English](../README.md) · [Русский](./README.ru.md) · [Deutsch](./README.de.md) · Français · [中文](./README.zh.md) · [日本語](./README.ja.md)

</div>

![Le panneau ClipboardPal](./screenshots/panel-effects.gif)

Un raccourci, et le panneau glisse par-dessus ce sur quoi vous travaillez. Choisissez une carte à
la souris, aux flèches, ou — en maintenant les modificateurs du raccourci — par un chiffre : le
contenu est collé directement dans l'application d'où vous venez, et le panneau disparaît.

---

## Nouveautés de la version 2.1

Après avoir sélectionné une zone, utilisez **Alt+1…4** pour choisir Capture, Annotation, Texte ou Vidéo. Déplacez ou supprimez un objet, annulez la modification, mettez un enregistrement en pause ou abandonnez-le. En plein écran, consultez les raccourcis indiqués dans l’éditeur. Les douze thèmes permettent de régler la densité des cartes et les effets.

Avec **Ctrl/Cmd+K**, ouvrez les actions adaptées à la carte ou changez de collection. Partagez jusqu’à 64 Kio de texte ou de résultat OCR par fichier chiffré, par association de deux minutes sur le réseau local ou via votre serveur WebDAV HTTPS. Transmettez le mot de passe séparément. Vérifiez le contenu sur le second appareil avant de l’ajouter à l’historique. Aucun transfert ne démarre en arrière-plan.

![Nouveautés de la version 2.1](./screenshots/capture-goals.ru.gif)

## L'essentiel

| | |
| --- | --- |
| **Trois espaces** | Historique, File d'attente et Corbeille, commutés depuis l'en-tête du panneau. |
| **File d'attente** | Mettez des éléments de côté avec **+**, puis collez-les l'un après l'autre. |
| **Recherche insensible à la disposition** | Sous-chaîne, expression régulière et indépendance du clavier : `адм` trouve `flv` et inversement. |
| **Emplacements rapides** | Maintenez les modificateurs, appuyez sur `1`…`0`, c'est collé. |
| **Le texte des images** | Chaque image copiée est lue automatiquement : les captures deviennent trouvables par leur contenu. |
| **OCR par zone** | Sélectionnez une région d'une image et n'obtenez que ce texte-là. |
| **Outil de capture** | Annotez une zone, copiez l’image ou le texte, enregistrez un fichier PNG, JPEG ou WebP ou créez une animation. |
| **Visionneuse** | Ouvrez un élément en taille réelle, zoomez, déplacez, enregistrez ailleurs. |
| **Six langues** | Anglais, russe, allemand, français, chinois, japonais. |
| **Portable** | Définissez `CLIPBOARDPAL_DATA_DIR` et tout le profil suit. |

---

## Installation

Téléchargez depuis la page [Releases](https://github.com/RASLK/ClipboardPal/releases) :

| Système | Fichier |
| --- | --- |
| Windows 10/11 x64 | `ClipboardPal-<version>-win64.msi` (installeur) ou `-win64.zip` (portable) |
| Windows x86 (32 bits) | `ClipboardPal-<version>-win32.msi` (installeur) ou `-win32.zip` (portable) |
| macOS 14+ | `ClipboardPal-<version>-macos-arm64.dmg` ou `-macos-intel.dmg` |
| Linux x64 | `ClipboardPal-<version>-linux-x64.AppImage` ou `-linux-x64.zip` |

Un fichier `.sha256sum` accompagne chaque téléchargement :

```bash
sha256sum -c ClipboardPal-2.2.0-win64.zip.sha256sum
```

Les versions macOS utilisent une signature ad hoc et sont distribuées sans notarisation Apple.

---

## Fonctionnement

### Le panneau

Cliquez sur le cercle ou le type pour sélectionner une carte sans la coller. Le corps de la carte exécute l’action habituelle. Le menu de l’icône indique si la collecte est suspendue. Avant de réduire la durée ou la taille de l’historique, vérifiez le nombre de cartes concernées et leur destination.

Le raccourci (**Win/Cmd + Shift + V** par défaut) ouvre la bande de cartes, `Esc` la referme. Le panneau s’ancre au bord de votre choix.

| Touche | Action |
| --- | --- |
| `↵` | Coller la carte sélectionnée |
| `←` `→` `↑` `↓` | ↑ et ↓ changent de carte. Dans une recherche, ← et → déplacent le curseur. |
| modificateurs + `1`…`0` | Coller la carte portant ce numéro |
| `Home` / `End` | Début ou fin de la recherche en cours. Sinon, première ou dernière carte. |
| `Ctrl + Tab` / `Ctrl + Shift + Tab` | Espace suivant / précédent |
| `Ctrl/Cmd + F` / `F2` | Accéder à la recherche / renommer la carte sélectionnée |
| `Ctrl/Cmd + K` | Ouvrir la palette des commandes disponibles |
| `Ctrl/Cmd + Z` | Annuler le dernier déplacement vers la corbeille tant que le message est affiché. Lors de la saisie, le champ de texte est prioritaire. |
| `Ctrl/Cmd + L` | Passer au mode d’affichage suivant |
| `Ctrl/Cmd + J` / `Ctrl/Cmd + P` | Ajouter une carte à la file principale ou l’en retirer / épingler ou désépingler |
| `Maj + ↵` / `Ctrl/Cmd + ↵` | Coller en texte brut / copier la carte sélectionnée |
| `Alt + ↑` / `Alt + ↓` / `Alt + Home` | Déplacer la carte vers le haut, vers le bas ou en première position parmi les cartes visibles de la file |
| `Ctrl/Cmd + clic` ou `Ctrl/Cmd + Espace` | Sélectionner ou désélectionner une carte à fusionner |
| `Ctrl/Cmd + E` | Ouvrir un brouillon avec le texte sélectionné ou le texte reconnu par OCR |
| `Ctrl/Cmd + D` / `Ctrl/Cmd + T` | Comparer deux cartes marquées / ouvrir les modèles de texte |
| `Ctrl + Shift + P` | Suspendre l’enregistrement de l’historique pendant 15 minutes ou le reprendre |
| taper du texte | Rechercher |
| `Esc` | Annuler le renommage ou effacer la sélection, puis fermer le panneau |

Le [menu **…**](./screenshots/panel-menu.ru.png) donne accès à la présentation du panneau, aux listes, aux modèles et aux actions sur la carte sélectionnée. Coller et Copier sont accessibles directement. Vider la file principale conserve les cartes dans l’historique.

Dans un nouveau profil, les cartes sont supprimées immédiatement par défaut. Dans les paramètres, ouvrez **Historique et confidentialité** et désactivez **Ignorer la corbeille**. Vous avez alors six secondes pour [annuler le déplacement](./screenshots/panel-undo.ru.png). Les copies plus récentes et les modifications ultérieures de la file sont conservées. En cas de doublon ou si l’historique est plein, la carte concernée reste dans la corbeille.

[Vérifiez le nombre de cartes](./screenshots/panel-clear.ru.png) avant une suppression définitive groupée. Depuis l’historique ou la zone de notification, la commande inclut toutes les cartes disponibles non épinglées de l’historique, même hors des résultats de recherche. La corbeille se vide séparément. Si la sélection a changé, rouvrez la confirmation. Les exemples montrent l’interface en russe.

`Ctrl/Cmd + L` fait défiler les modes **Cartes**, **Lignes compactes** et **Aperçu scindé**.
Vous pouvez aussi choisir le mode dans **… → Affichage du panneau**. ClipboardPal mémorise ce choix.

Le champ de recherche et les filtres se réinitialisent séparément. Le menu des filtres permet de
choisir le type, l’application source, le statut d’épinglage et la date. Quand `.*` est désactivé,
essayez par exemple `type:image facture`, `type:link` ou `type:text` dans la recherche.

La recherche surligne les correspondances visibles dans les cartes, les lignes compactes et l’aperçu scindé, jusqu’à 16 passages par champ. Pour une expression régulière, la première correspondance est surlignée si elle est visible et contient au moins un caractère. Si elle est de longueur nulle, le texte reste sans surlignage. Pour afficher les mêmes résultats dans le même ordre sans surlignage, désactivez **Surligner les résultats** dans **Paramètres → Copier-coller → Recherche**.

Activez **Suggérer une correction** dans les paramètres de recherche. Si un mot de 4 à 32 lettres ne donne aucun résultat, un mot de la vue actuelle peut être proposé. Par exemple, pour `proejt`, choisissez **Rechercher « projet » ?**. Seul le mot est remplacé et la recherche reprend avec les mêmes filtres, sans collage ni modification de l’ordre de la file. Les suggestions sont locales, désactivées par défaut et indisponibles avec les expressions régulières.

Ouvrez **Collections intelligentes** dans le menu des filtres ou la palette de commandes.
**Enregistrer la recherche actuelle** permet de nommer la recherche et ses filtres. ClipboardPal
recherche à nouveau les cartes correspondantes quand vous appliquez la collection. La suppression
porte uniquement sur la règle.

Pour réunir plusieurs extraits, marquez-les dans l’ordre voulu, puis cliquez sur **T** dans la barre
d’outils ou appuyez sur `Ctrl/Cmd + E`. Choisissez un séparateur dans le brouillon. Le menu **Actions**
propose 19 opérations, par exemple mettre en forme ou compacter le JSON, transformer des lignes en
tableau JSON ou en clause SQL `IN`, ou retirer les paramètres de suivi d’un lien. Le brouillon suggère
une action adaptée au texte. Vous pouvez annuler la dernière action. Le brouillon passe dans le
presse-papiers uniquement quand vous cliquez sur **Copier**.

Avec deux cartes marquées, `Ctrl/Cmd + D` compare leur texte dans l’ordre de sélection, ligne par ligne
ou selon la structure JSON. `Ctrl/Cmd + T` ouvre les **Modèles de texte**. Utilisez `{{nom}}` pour
un champ de saisie, `{{date}}` et `{{time}}` pour la date et l’heure locales, et `{{clip}}` pour le
texte de la carte sélectionnée. Vérifiez l’aperçu avant de copier le résultat.

Le menu **…** propose une pause de 5, 15, 30 ou 60 minutes pour la session en cours. L’icône de
la zone de notification permet aussi de suspendre l’historique 15 minutes ou de le reprendre.
Les réglages du panneau permettent de choisir l’écran sous le pointeur ou l’écran principal.
L’animation d’ouverture peut être désactivée dans **Apparence**.

Tant que les modificateurs sont maintenus, chaque carte porte son numéro : vous appuyez exactement
sur le chiffre que vous voyez.

Sélectionnez une fiche et ouvrez **Filtres → Collections**. Ajoutez-la à une collection nouvelle ou existante. **Ouvrir** affiche les fiches dans l’ordre de l’historique. Cliquez sur le nom pour quitter la collection. Retirer une fiche de la collection la laisse dans l’historique. Les règles de conservation habituelles restent en vigueur.

Sélectionnez une carte dans l’historique, puis ouvrez **Filtres → Files d’attente nommées** ou cherchez **Files d’attente nommées** dans la palette de commandes (`Ctrl/Cmd + K`). Lors de la création d’une file, cochez **Ajouter la carte sélectionnée**. Pour une file existante, sélectionnez-la et cliquez sur **Ajouter la carte en fin de file**. Cliquez sur **Ouvrir** pour afficher la file, puis utilisez `Alt + ↑` ou `Alt + ↓` (Option sur Mac) pour déplacer les cartes visibles. Le panneau garde la file choisie quand vous le masquez. Cliquez sur le nom de la file dans l’en-tête pour revenir à la file principale. Utilisez **+** ou `Ctrl/Cmd + J` pour ajouter une carte à la file principale.

Si l’option **Retirer de la file après le collage** est activée, ClipboardPal ne retire la carte qu’après l’envoi de l’événement de collage à l’application cible. En cas de conflit lors de l’enregistrement, la version la plus récente de la file est conservée et le collage n’est pas relancé. Cliquez sur **Vérifier la file** pour contrôler l’ordre.

**Coller champ par champ…** — Placez le curseur dans le premier champ et ouvrez le panneau. Dans la file principale ou une file nommée, affichez uniquement des cartes de texte enregistrées, au moins deux sur la page en cours. Utilisez le filtre Texte pour masquer les images. Démarrez la commande dans les options ou la palette (`Ctrl/Cmd+K`). L’ordre des cartes est fixé à ce moment.

Vérifiez l’aperçu puis appuyez sur `Entrée` ou cliquez sur **Coller**. Passez au champ suivant de la même fenêtre, rouvrez le panneau et confirmez chaque collage. Pour les textes longs, seul le début apparaît dans l’aperçu. Le texte entier est collé. `Échap` met fin à la série. Chaque étape expire après deux minutes. Si la fenêtre ou la saisie ne peut pas être vérifiée, utilisez la copie habituelle. Vérifiez le champ avant tout nouvel essai.

Les outils de texte convertissent UTF-8 en Base64 et inversement, extraient le nom du fichier et le dossier parent et convertissent les chemins absolus en URL de fichier et inversement, sans ouvrir de fichier. Vérifiez le brouillon. La copie est bloquée si un caractère nul risque de tronquer le texte.

### Reconnaissance de texte

Les images sont lues dès leur capture et leur texte rejoint l'index de recherche : une capture de
facture se retrouve par le montant imprimé dessus.

![Réglages de reconnaissance](./screenshots/settings-recognition.png)

**Vérifier les moteurs** indique quels moteurs OCR sont disponibles sur cette machine.

| Système | Ordre des moteurs |
| --- | --- |
| macOS Apple Silicon | Apple Vision → PP-OCRv5 (macOS 14+) intégré |
| macOS Intel | Apple Vision |
| Windows x64 | PP-OCRv5 intégré → Windows.Media.Ocr |
| Windows x86 | Windows.Media.Ocr avec un module linguistique OCR installé |
| Linux | PP-OCRv5 intégré |

Le modèle PP-OCRv5 intégré lit les alphabets latin et cyrillique, se trouve dans l'exécutable et
fonctionne hors ligne : rien à installer, rien à télécharger. Un souci ? Demandez à l'application :

```bash
ClipboardPal --ocr-doctor              # quels moteurs sont prêts
ClipboardPal --ocr-doctor image.png    # et ce que chacun lit dans un fichier
```

Le badge **OCR** d'une carte image ouvre le sélecteur de zone : tracez un cadre, ajustez les
poignées, zoomez à la molette. Le texte reconnu va dans le presse-papiers et devient une carte à
part entière.

La loupe agrandit les pixels de l’image figée sans nouvelle capture. La vérification OCR propose un aperçu local du texte, du code, des colonnes et des nombres avant de valider la mise en forme et de copier le texte.

Dans l’éditeur de capture, le crayon à côté de **Copier le texte** ouvre **Vérifier le texte**.
Examinez la zone et corrigez le texte reconnu. En le copiant, vous l’ajoutez aussi à l’historique.
Fermez la fenêtre pour abandonner le brouillon OCR.

### Un retour discret

Après la reconnaissance de texte ou l’enregistrement d’une capture, un symbole du thème apparaît brièvement. En cas d’erreur, une croix s’accompagne d’une explication.

<div align="center">
  <img src="./screenshots/flash-winter.png" alt="Confirmation" width="116">
</div>

### Regarder une image de près

150 pixels de carte suffisent à reconnaître une capture, pas à la lire. Le bouton en forme d'œil
ouvre la vue pleine taille : molette pour zoomer, glisser pour déplacer, double clic pour basculer
entre ajusté et 100 %. L’épingle garde l’image au premier plan.

![Visionneuse d'images](./screenshots/image-viewer.png)

### Comparer deux images

Marquez deux images dans l’ordre voulu avec Ctrl/Cmd + clic ou Ctrl/Cmd + espace. Appuyez sur **Entrée** ou choisissez **Comparer les images** dans la palette de commandes. La molette ou +/− modifie le zoom des deux vues. Faites glisser les images pour les déplacer ensemble. **F** adapte les images à la fenêtre et **Échap** ferme la comparaison.

Si les dimensions correspondent, la **Carte des différences** affiche les modifications en jaune. Un cercle indique la première sur la carte réduite. Le décompte porte sur les pixels d’origine, y compris les pixels transparents. Les images de tailles différentes s’affichent côte à côte sans décompte. Utilisez des PNG fixes enregistrés dans l’historique, avec au plus 8 bits par canal. La reconnaissance de texte est facultative. Si les deux images contiennent du texte reconnu, Ctrl/Cmd + D le compare et Ctrl/Cmd + E ouvre le brouillon. Le presse-papiers reste inchangé.

### Capturer ou enregistrer une zone

En cas d’échec de l’enregistrement d’une image ou de la reconnaissance du texte, réessayez sur la même image. Si vous annulez le choix du fichier vidéo ou si l’écriture échoue, vous pouvez réessayer, choisir un autre emplacement ou abandonner la vidéo. Le fichier temporaire disparaît à la fermeture de ClipboardPal.

Dans la version actuelle du code source, **Cmd+Shift+7** sous macOS ou **Ctrl+Shift+7** sous Windows et Linux ouvre l’éditeur. Faites glisser le pointeur pour sélectionner une zone. Les boutons affichent le nom de l’outil. Laissez le pointeur sur un outil pendant 0,8 seconde pour afficher un exemple à côté de la barre. Avec la touche Tab, l’exemple apparaît immédiatement.

Le réglage par défaut se trouve dans **Captures et enregistrement**. Vous pouvez aussi changer de mode directement dans l’éditeur.

- **Au raccourci** utilise la première image disponible après l’appui sur le raccourci.
- **À la validation** capture l’écran au moment d’enregistrer, de copier ou d’appuyer sur **Échap**.
- **Figer maintenant** fige l’image affichée dans l’éditeur.

**Dernière zone** réutilise le dernier cadre validé pour une nouvelle capture, si la zone est
disponible. Avec l’outil **Zone**, utilisez **Ajuster la zone** ou les flèches pour déplacer le cadre.
Avec `Maj` et les flèches, vous le redimensionnez à partir du coin inférieur droit.

Sélectionnez une zone, puis cliquez sur **Rafale**. La capture de la série commence à ce moment-là. Elle dure au maximum cinq secondes, à raison d’environ une image toutes les 350 ms, dans la limite de 15 PNG et de 80 Mio au total. Un événement très bref peut tomber entre deux images. Vous pouvez arrêter la rafale plus tôt avec le raccourci de capture ou depuis le menu de l’icône de l’application. Un curseur s’affiche ensuite automatiquement pour choisir l’image. Le cadre garde sa position et ses dimensions tant que la rafale est sélectionnée. Revenez à une autre source d’image pour l’ajuster.

Ouvrez la **Pellicule** à côté du curseur. **Utiliser l’image** ramène le cliché choisi dans l’éditeur. Pour un extrait, marquez deux images distinctes avec **Démarrer ici** et **Terminer ici**. Les deux sont incluses. Enregistrez en GIF, WebP ou MP4 avec FFmpeg configuré en local. ClipboardPal mémorise le format et applique les annotations à chaque image sans nouvelle capture. Échap annule l’export en cours ou ferme la pellicule sans rien copier. [Voir la pellicule](./screenshots/burst-strip.ru.png).

Cliquez sur les deux cadres à côté du crayon OCR pour ouvrir **Texte par zone**. Tracez jusqu’à huit cadres ou appuyez sur Espace dans l’image pour en ajouter un. Les flèches déplacent le cadre et Maj + flèches le redimensionne. Maintenez Alt pour avancer de dix pixels. Cliquez sur **Reconnaître le texte**, classez les lignes et choisissez un séparateur. **Assembler le texte** ouvre le brouillon. Une nouvelle tentative conserve les résultats obtenus. Dans un brouillon existant, **Par zone** permet de vérifier le texte avant de l’ajouter ou de remplacer le contenu. Seul **Copier** écrit dans le presse-papiers. [Voir la sélection](./screenshots/ocr-regions.ru.png).

Si les images sont trop grandes pour un extrait, choisissez une image fixe ou effectuez une nouvelle rafale sur une zone plus petite. En plein écran 6K, utilisez la pellicule pour choisir une image. En 8K, utilisez le curseur de l’éditeur. Si une annotation dépasse de la fenêtre, rétablissez sa taille pour conserver les zones masquées.

- **Échap** ferme d’abord le menu d’outil ouvert. Avec une sélection valide, **Échap** copie le PNG annoté dans le presse-papiers et l’ajoute à l’historique. Sans sélection, cette touche annule la capture.
- Choisissez un dossier au premier enregistrement d’un fichier. **Enregistrer** réutilise ensuite ce dossier automatiquement. Vous pouvez aussi définir le dossier dans les réglages ou activer **Demander où enregistrer**. Le menu à côté d’**Enregistrer** permet de modifier le format et la qualité pour une seule capture. **Enregistrer sous…** permet de choisir un autre emplacement pour cette capture.
- Le menu à côté de **Filmer** permet de choisir la **Durée maximale** et le format. L’enregistrement filme la zone de l’écran en direct, même si l’éditeur affiche une image figée. Il est sans son, à 5, 10 ou 15 images par seconde au choix, et dure de 2 à 30 secondes, cinq par défaut. Vous pouvez choisir le WebP animé, le GIF jusqu’à 256 couleurs ou le MP4 si FFmpeg est configuré. L’éditeur mémorise le dernier format choisi. La durée et la qualité réglées ici valent pour cet enregistrement uniquement. Appuyez de nouveau sur le raccourci pour arrêter et enregistrer avant la fin. Le menu de l’icône de l’application permet d’abandonner l’enregistrement.
- Dans le menu d’enregistrement, **Dans 3 s** laisse trois secondes de préparation avant de filmer.

FFmpeg est à installer séparément. Pour enregistrer en MP4, définissez `CLIPBOARDPAL_FFMPEG` avant
le lancement avec le chemin absolu de l’exécutable FFmpeg local compatible avec `libx264`. Le MP4
est encodé en H.264 avec perte, même avec une qualité de 100. Si la largeur est impaire, une colonne
de pixels est ajoutée à droite. Si la hauteur est impaire, une ligne est ajoutée en bas. En cas d’échec
du MP4, ClipboardPal affiche l’erreur et met fin à la tentative. Pour un nouvel enregistrement en GIF
ou en WebP, choisissez explicitement le format.

[Voir les outils en action (interface en russe)](./screenshots/editor-motion.ru.webp) · [Choisir une image de la rafale (interface en russe)](./screenshots/editor-recent.ru.png)

![Captures et enregistrement](./screenshots/settings-capture.png)

Après la sélection, choisissez les proportions ou saisissez la largeur et la hauteur exactes. Échap annule la saisie en cours. Les images figées utilisent les pixels de l’image, la capture en direct utilise les points sur macOS et les pixels de l’écran sur Windows et Linux. Sans confirmation après cinq secondes, vérifiez le presse-papiers. Le brouillon OCR reste visible et peut être fermé.

### Réglages

La recherche couvre les huit rubriques. Dans **Apparence**, choisissez le thème du système, clair, sombre, **Crépuscule**, **Nouvel an**, Graphite, Nordique, Aurore, Forêt, Papier, Minuit ou Automne.

Le bouton **Effet de sauvegarde** permet de voir l’animation sans créer de fichier. Dans le [thème du Nouvel an](./screenshots/winter-motion.ru.webp), la neige tombe parmi les guirlandes lumineuses et les boules de Noël. Un flocon confirme l’enregistrement. **Réduire les animations** conserve le décor immobile.

![Thème du Nouvel an](./screenshots/settings-new-year.png)

---

## Ligne de commande

| Option | Effet |
| --- | --- |
| `--show-panel` | Démarrer avec le panneau ouvert |
| `--settings` | Démarrer avec la fenêtre de réglages ouverte |
| `--screenshot` | Démarrer l'outil de capture de zone |
| `--status` | Consulter l’état de l’instance de ce profil sans démarrer ClipboardPal |
| `--ocr-doctor [fichier]` | Afficher le diagnostic des moteurs et quitter |

Si le fichier settings.json est illisible ou utilise un schéma plus récent, ClipboardPal garde l’historique fermé et désactive la surveillance. Consultez le message dans la barre des menus ou lancez `--status`. Vérifiez le fichier, les autorisations et la version de l’application, puis redémarrez ClipboardPal. Gardez le fichier original jusqu’à la vérification de la copie.

Si une instance utilise déjà ce profil, un nouvel appel avec `--show-panel`, `--settings` ou
`--screenshot` lui transmet la commande. Sans option, l’appel indique que l’instance est déjà lancée.

| Variable | Effet |
| --- | --- |
| `CLIPBOARDPAL_DATA_DIR` | Où vivent historique, réglages et images — clé USB, profil de test, seconde instance |
| `CLIPBOARDPAL_FFMPEG` | Chemin absolu de l’exécutable FFmpeg local compatible avec `libx264` pour le MP4 |

---

## Vos données

L’historique et l’OCR restent sur la machine. La recherche et le téléchargement des mises à jour
contactent GitHub. Si les aperçus de liens sont activés, l’application interroge les URL copiées.
Dans **Réglages → Général → Diagnostic de ClipboardPal**, vous pouvez consulter l’état des
raccourcis, mesurer la réactivité de l’interface, vérifier l’OCR et enregistrer un rapport de synthèse.

```
%LocalAppData%/ClipboardPal/                  (Windows)
~/Library/Application Support/ClipboardPal/   (macOS)
~/.local/share/ClipboardPal/                  (Linux)
  history.json      les éléments, dans un format documenté et compatible en avant
  settings.json     tout ce que la fenêtre de réglages modifie
  saved-searches.json  règles des collections intelligentes du profil
  images/           les images capturées
  backups/          copies faites avant une réécriture risquée
```

Une mise à jour conserve le chemin des données. Si l’historique est illisible, l’enregistrement est
suspendu. Dans **Historique et confidentialité**, vous pouvez restaurer la dernière copie lisible
si elle est disponible. L’original endommagé est archivé dans `backups/`. Effacer tout
l’historique supprime la copie de récupération et conserve les archives des fichiers endommagés.
Sous macOS, un élément marqué comme confidentiel dans le presse-papiers est exclu de l’historique
quels que soient les réglages d’exclusion.

Dans **Historique et confidentialité → Applications exclues**, choisissez les applications dont les
copies doivent être ignorées. Sur macOS, ClipboardPal tient compte de la source déclarée et des
changements d’application active. Avec des exclusions, il ignore les copies ambiguës lors d’un
changement. Une écriture en arrière-plan sans source déclarée peut être attribuée à l’application active.

Sous Linux, l’identification de la source nécessite une session X11 locale avec XFixes et XRes 1.2. Si des exclusions sont actives, les copies externes de source invérifiable sont ignorées, y compris sous Wayland.

Sous Linux, le collage automatique nécessite une fenêtre X11 vérifiée. Sous Wayland ou si la destination est inconnue, collez manuellement dans la fenêtre voulue. L’élément reste dans la file.

Dans **Historique et confidentialité → Espace de stockage local utilisé**, choisissez **Mesurer
l’espace utilisé** pour voir la taille de l’historique, des PNG enregistrés, de la copie de
récupération et des archives.

Avant d’effacer l’historique, [vérifiez le nombre de fiches](./screenshots/history-clear.ru.png) dans l’historique et la corbeille, ainsi que celles dont le PNG est indisponible. Le total inclut déjà les fiches épinglées et la file principale. Si la liste change, ouvrez à nouveau l’aperçu. La copie de récupération est aussi supprimée. Le presse-papiers du système, les fichiers exportés et les archives d’historiques endommagés sont conservés.

La rubrique **Sauvegarde de l’historique** permet de créer un fichier `.clipboardpal` protégé par mot de passe ou sans chiffrement.
Il contient l’historique enregistré, dont la corbeille, les textes OCR, la file principale et les files nommées avec l’ordre de leurs cartes, les collections manuelles et les PNG associés.
Les réglages, les modèles et les collections intelligentes sont exclus.
**Restaurer dans un nouveau profil…** crée un profil séparé avec la surveillance du presse-papiers
désactivée. Les éléments restaurés dans la corbeille sont conservés pendant 30 jours à partir de la
première ouverture du nouveau profil. Pour l’ouvrir, définissez `CLIPBOARDPAL_DATA_DIR` sur le chemin
complet affiché après la restauration.

---

## Compiler depuis les sources

Nécessite le [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
git clone https://github.com/RASLK/ClipboardPal.git
cd ClipboardPal
dotnet run --project src/ClipboardPal.App -c Release
```

Une publication avec un identifiant d’exécution produit un exécutable autonome de taille réduite.
Le modèle PP-OCRv5 est inclus pour les architectures indiquées dans le tableau OCR.

```bash
dotnet publish src/ClipboardPal.App -c Release -r win-x64   -o publish/win-x64
dotnet publish src/ClipboardPal.App -c Release -r osx-arm64 -o publish/osx-arm64
dotnet publish src/ClipboardPal.App -c Release -r linux-x64 -o publish/linux-x64
```

À la racine, lancez `dotnet test ClipboardPal.sln -c Release`. Dans `src/ClipboardPal.App`, lancez `dotnet run` pour démarrer en arrière-plan ou `dotnet run -- --show-panel` pour ouvrir le panneau immédiatement.

| Workflow | Artefacts |
| --- | --- |
| `windows-pack.yml` | `.msi`, `.zip`, `.sha256sum` |
| `macos-pack.yml` | `.dmg`, `.sha256sum` |
| `linux-pack.yml` | `.AppImage`, `.zip`, `.sha256sum` |
| `ci.yml` | teste les PR, compile pour Windows, Linux et macOS et conserve les builds de vérification pendant 7 jours |
| `release-branch.yml` | vérifie que le commit appartient à `main` et retient la plus élevée des deux versions, celle du projet ou le correctif suivant |
| `release.yml` | publie une version à partir d’un tag `vX.Y.Z` après les vérifications. Un lancement manuel depuis une branche prépare uniquement les paquets |
| `release-publish.yml` | vérifie le commit, les huit paquets et les sommes SHA-256 avant et après publication |

---

## Architecture

[Dépendances et capture](./ARCHITECTURE.md) · [Guide de développement](../AGENTS.md)

```
src/
  ClipboardPal.Core/    modèles, view models, stockage, contrats de plateforme
  ClipboardPal.App/     interface Avalonia et implémentations par plateforme
```

`ClipboardPal.Core` ignore tout d'Avalonia ; le spécifique à la plateforme est derrière un contrat
(`IClipboardWatcher`, `IGlobalHotkeyService`, `IPasteService`, `IOcrService`, `IFeedbackOverlay`, …)
et implémenté sous `App/Platform/`.

| Couche | Choix |
| --- | --- |
| Interface | Avalonia 11 avec FluentTheme, liaisons compilées |
| Exécution | .NET 10 |
| MVVM | Générateurs CommunityToolkit.Mvvm, propriétés partielles |
| Raccourcis et pointeur | SharpHook (libuiohook) |
| OCR | Apple Vision / Windows.Media.Ocr / PP-OCRv5 sur ONNX Runtime |
| Sérialisation | Génération de source System.Text.Json |

---

## Licence

Voir le fichier de licence du dépôt s'il existe ; à défaut, tous droits réservés à l'auteur.
