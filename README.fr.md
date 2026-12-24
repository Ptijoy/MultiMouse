# MultiMouse

[English](README.md) · **Français**

*by Ptijoy*

Plusieurs personnes sur le même PC Windows, chacune avec sa souris, son clavier et sa fenêtre.

## Utilisation

1. Lancez `MultiMouse.exe` (à compiler, voir ci-dessous).
2. Bougez chaque souris : chacune devient une personne.
3. Pour chaque personne, cliquez « Choisir son clavier » puis tapez une touche sur son clavier.
4. La vitesse du curseur se règle dans la fenêtre.

**Arrêt d'urgence, depuis n'importe quel clavier : `Ctrl + Alt + M`.**

## Compilation

```
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /codepage:65001 /target:winexe /optimize /out:MultiMouse.exe MultiMouse.cs
```

## Télécharger

Va dans [Releases](https://github.com/Ptijoy/MultiMouse/releases) et prends `MultiMouse.exe` (sans installation) ou `MultiMouse.msi` (installateur).

## Pas de signature : l'avertissement est normal

Les `.exe` et `.msi` de ce projet **ne sont pas signés** (un certificat de signature est payant).
Windows SmartScreen peut afficher « Windows a protégé votre ordinateur », et certains antivirus
peuvent signaler un programme non signé et peu téléchargé (faux positif).

- SmartScreen : **Informations complémentaires → Exécuter quand même**.
- Télécharge uniquement depuis la page [Releases](https://github.com/Ptijoy/MultiMouse/releases) de ce dépôt.
- Pour vérifier un fichier, compare son empreinte : `Get-FileHash .\MultiMouse.exe -Algorithm SHA256`
- En cas de doute, ne désactive pas ton antivirus : compile toi-même depuis le code source.
