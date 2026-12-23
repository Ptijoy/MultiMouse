# MultiSouris

*by Ptijoy*

Plusieurs personnes sur le même PC Windows, chacune avec sa souris, son clavier et sa fenêtre.

## Utilisation

1. Lancez `MultiSouris.exe` (à compiler, voir ci-dessous).
2. Bougez chaque souris : chacune devient une personne.
3. Pour chaque personne, cliquez « Choisir son clavier » puis tapez une touche sur son clavier.
4. La vitesse du curseur se règle dans la fenêtre.

**Arrêt d'urgence, depuis n'importe quel clavier : `Ctrl + Alt + M`.**

## Compilation

```
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /codepage:65001 /target:winexe /optimize /out:MultiSouris.exe MultiSouris.cs
```
