# Validation manuelle sur Windows

À réaliser avant de considérer la reconnaissance prête pour un duel. Les tests unitaires ne mesurent pas sa précision réelle.

La CI vérifie aussi le contrôle de progression extrait du vrai XAML et lance l’EXE publié via `scripts/Test-PublishedStartup.ps1` : fenêtre de configuration visible et réactive, puis fermeture avec code 0. Aucun jeu, scan ou clic de jeu n’est lancé par ce test.

Deux régressions sont couvertes : la progression en lecture seule ne doit pas recevoir une liaison WPF bidirectionnelle, et fermer la configuration sans avoir lancé l’observation ne doit pas déclencher un second `Close()` pendant l’événement `Closing`. Le test de l’EXE attend également les erreurs de rendu différées ; en cas de crash, il affiche l’événement `.NET Runtime` associé à cette exécution. L’archive Windows n’est publiée que si ce contrôle réussit.

Pour vérifier un dossier publié localement dans PowerShell 7 :

```powershell
./scripts/Test-PublishedStartup.ps1 -Executable ./artifacts/windows-x64/YuGiOhOverlay.UI.exe
```

1. **Démo** : les deux cartes fictives et le combo apparaissent après trois observations ; changer d'étape, suspendre et relancer. Aucune fenêtre de jeu n'est nécessaire et aucun clic n'est émis.
2. **Import** : synchroniser le lien Blue-Eyes, vérifier les exclusions, ouvrir une source et comparer l'ordre des étapes, leurs annotations, les notes et les conditions avec le site. Débrancher le réseau après synchronisation : le catalogue reste chargeable. Une URL invalide ou un JSON de version inconnue doit afficher une erreur sans remplacer le catalogue précédent.
3. **Calibration** Tester 1920×1080 et 2560×1440, DPI 100 et 150 %, fenêtres déplacées et écran secondaire. Ouvrir la calibration du terrain. Les réglages doivent disparaître, la main mémorisée apparaît en jaune. Essayer un tracé trop petit puis un chevauchement. Le sélecteur reste ouvert. Tracer le terrain au ras de la main, relâcher et vérifier les dimensions près du bouton. Relancer l’application, rouvrir le sélecteur et vérifier le cadre vert. Annuler avec Échap et vérifier que les deux zones sont conservées. Pendant une étape d’invocation avec suivi automatique, seul le terrain allié doit apparaître dans le diagnostic. Un changement de ratio ou DPI doit demander la recalibration de la zone concernée.
4. **Reconnaissance** : vérifier une main stable de 5 puis 6 cartes ; deux exemplaires identiques, cartes alternatives, main inclinée/recouverte et animation de pioche. Relever vrais positifs, faux positifs et inconnues. Ne pas considérer une absence de faux positifs sur une seule image comme une mesure de précision générale.
5. **Consolidation** Vérifier qu’une carte intermittente ne fait disparaître que les suggestions qui en dépendent. Chaque nouvel exemplaire doit rester visible plusieurs images avant de compter. Comparer les quantités indiquées sous chaque suggestion à la main. Un guide suivi masque les cartes de départ et arrête leur recherche. Quitter le combo impose une nouvelle confirmation. Suspendre puis relancer doit conserver le guide.
6. **Suspension** : Alt+Tab, minimiser, fermer la fenêtre cible, Ctrl+F2 et fermeture de l'application. Aucune nouvelle capture après arrêt ; aucun état ancien ne doit redevenir une suggestion après reprise sans stabilisation.
7. **Overlay** Vérifier le contraste et le défilement à 360 px de largeur, le déplacement, le redimensionnement, les raccourcis et les clics traversants. En mode interactif, sélectionner le deuxième combo et laisser passer plusieurs analyses. Le jeu doit rester au premier plan et le combo doit rester sélectionné tant qu’il est compatible. Vérifier le retour en haut du guide à chaque changement d’étape.
8. **Budget CPU** : relever les temps capture/vision/décision pour le catalogue choisi. En cas de dépassement de l'âge maximal de l'état, aucune recommandation ne doit être émise. Ajuster la ROI, le nombre de caractéristiques ou les seuils après mesures ; ne pas abaisser les seuils pour forcer une identification.

Aucune capture utilisateur ni illustration de carte téléchargée n'est commitée. Les fixtures de vision du dépôt sont générées par `YuGiOhOverlay.Vision.Tests/SiftRecognitionTests.cs` avec une graine constante et des tolérances explicites.

Le test WPF de calibration ouvre brièvement une fenêtre synthétique et le sélecteur. Il vérifie la correction du tracé, la sauvegarde, la relecture et l’annulation sans écrire dans le profil utilisateur. Sur un bureau Windows interactif, `dotnet test YuGiOhOverlay.UI.Tests -c Release --environment YUGIOH_TEST_DESKTOP_CAPTURE=1` vérifie également les dimensions et la couleur de la capture GDI de cette fenêtre. Laisser la fenêtre de test au premier plan pendant l’exécution.

9. **Suivi automatique** : resynchroniser le catalogue ; calibrer le terrain allié sans main/adversaire ; suivre une étape d’ajout à la main ou d’invocation, attendre sa base stable puis exécuter l’action dans le jeu. L’étape ne doit avancer qu’une fois. Une carte déjà présente, un score faible ou une animation d’une seule image ne doit pas suffire. Tester deux exemplaires et des changements de taille de fenêtre.
10. **Limites de l’indice** : vérifier qu’une étape d’effet seul, une branche conditionnelle ou un ancien guide v2 reste manuel. Une action différente qui fait apparaître la même carte peut tromper l’indice ; relever ces cas pour décider si le suivi automatique convient au deck. Mesurer la précision sur les deux ROI avant de s’y fier.
11. **Lisibilité** : noms en évidence, action dans un badge, annotation distincte, connecteurs et choix manuels conservés. Comparer un combo importé avec sa page source, y compris les branches. Les textes libres de l’auteur ne sont pas traduits automatiquement.
