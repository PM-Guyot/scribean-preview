# Scriban HTML Preview (JavaScript pur)

Extension VS Code pour afficher un template HTML contenant des expressions `{{ ... }}` sans disposer des données serveur.

## Installation (méthode sans npm)

1. Décompresser le ZIP.
2. Copier le dossier `scriban-preview` dans le répertoire des extensions VS Code :
   - Windows : `%USERPROFILE%\.vscode\extensions\scriban-preview-0.1.0`
   - Linux/macOS : `~/.vscode/extensions/scriban-preview-0.1.0`
   Le dossier final doit contenir directement `package.json`, `extension.js` et `preview.js`.
3. Redémarrer VS Code, ou lancer **Developer: Reload Window** dans la palette de commandes (`Ctrl+Shift+P`).
4. Ouvrir un fichier `.html`, `.scriban` ou `.sbn`.
5. `Ctrl+Shift+P` puis **Scriban: Open HTML Preview**.

## Utilisation

- **Simulation** : remplace les expressions simples par leur nom (`{{ client.nom }}` devient `client.nom`).
- **Nettoyage** : retire les expressions simples.
- **JSON** : cliquer sur **Choisir JSON** pour charger un fichier de données. Les propriétés simples et les boucles `for item in items` sont prises en charge.
- **Condition** : sélectionner la première branche ou `else / dernière branche` pour les conditions sans données ou non résolues.
- Les changements du template sont pris en compte automatiquement. Les modifications CSS locales déclenchent aussi une actualisation.

### Exemple

Dans `examples/template.html`, ouvrir la prévisualisation. Pour tester le mode JSON, choisir `examples/data.json`.

## Limites importantes

- **Ce n'est pas le moteur officiel Scriban** : analyseur simplifié, adapté à la visualisation de structure HTML.
- Expressions complexes, filtres/pipes, fonctions, `include`, `import`, affectations, `case` et autres fonctionnalités avancées ne sont pas exécutées.
- Conditions JSON : booléens, propriétés simples et comparaisons de base. Conditions inconnues utilisent le sélecteur de branche.
- Boucles JSON limitées à 100 éléments. Sans JSON, une seule itération fictive est conservée.
- Un `{{ ... }}` dans un script/style ou dans du texte non-Scriban peut être traité comme une expression.
- Scripts HTML retirés volontairement. Le rendu Webview est isolé ; les ressources distantes peuvent être bloquées par la politique de sécurité.
- Le rendu A4 dépend des styles CSS du template et de la taille du panneau, ce n'est pas un moteur de pagination PDF.
- Pour un rendu **exactement identique** à Scriban, il faudrait intégrer le moteur Scriban .NET (non inclus).

## Développement

JavaScript CommonJS uniquement. **Pas de TypeScript, compilation, npm install ni dépendance externe**. `node --test test.js` lance les tests si Node.js est installé.

## Désinstallation

Fermer VS Code et supprimer le dossier `scriban-preview-0.1.0` de `.vscode/extensions`.
