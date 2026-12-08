# Changelog

PEAK Versus 0.1.4
========
	- Scoutmaster réparé (bug hérité de PvPEAK) : il plantait à chaque recherche de cible et ne chassait jamais personne. Comme dans PEAK, il s'en prend maintenant à un joueur parti très loin devant son coéquipier, et laisse tranquille une équipe dont il ne reste qu'un joueur debout

PEAK Versus 0.1.3
========
	- Installeur : vérifie si PEAK est installé, et le dit avec humour quand il ne l'est pas (ou quand Steam lui-même manque). Si Steam connaît PEAK mais que son dossier est introuvable, il demande le chemin comme avant
	- Touches : les boutons latéraux de la souris s'appellent « Bouton latéral arrière » et « Bouton latéral avant » dans le menu

PEAK Versus 0.1.2
========
	- Touches réglables en jeu : options (F6), section « Mes touches ». Clic molette et boutons latéraux de la souris acceptés, échange automatique si la touche sert déjà à une autre action Versus, alerte si elle sert aussi dans PEAK
	- Le HUD affiche les touches telles qu'elles sont écrites sur le clavier du joueur (AZERTY compris)
	- Pas de faim en attendant l'autre équipe à un feu éteint (sauf feu gelé), et le HUD explique pourquoi le feu ne s'allume pas encore
	- Boutique : inventaire plein = achat refusé et remboursé. Avant, l'objet atterrissait dans un emplacement temporaire inaccessible : impossible de le tenir, de le lâcher ou de le planter
	- Un objet coincé dans cet emplacement temporaire est maintenant mis en main automatiquement : on peut le lâcher ou le poser en changeant d'emplacement
	- Piège de feu moins cher : 2 pts de cagnotte d'équipe au lieu de 4, et 1 pt avec « Pièges en promo » au lieu de 2

PEAK Versus 0.1.1
========
Compatibilité PEAK 3.1.0.
	- Réapparition au feu de camp réparée : les morts sont bien ranimés quand le feu s'allume (l'appel au jeu manquait un paramètre)
	- Spawns séparés réparés : depuis PEAK 3.1, seul l'hôte peut téléporter un joueur, la demande passe donc par lui
	- Les joueurs arrivés après le réglage des options (F6) reçoivent maintenant les options de l'hôte
	- Menu de test (F8) réservé à l'hôte : les autres joueurs ne peuvent plus se donner objets ou points
	- Plus d'erreur quand un joueur sans équipe quitte la partie

PEAK Versus 0.1.0
========
Premier jet de PEAK Versus, construit sur PvPEAK 1.1.0.
	- Mode 2v2 : fin « pacte ou mêlée » au sommet, victoire aux points en cas d'extraction mixte
	- Poussée, cheville, trahison et marque PARJURE, dettes d'honneur et points de fair-play
	- Objets : ciseaux, piton défectueux, loupe, piège de feu, encens du retour, reliques, Bing Bong mascotte
	- Points aux feux, boutique, cagnotte d'équipe, missions secrètes, rattrapage
	- Vote du danger montant, modificateurs de biome, chronique de fin
	- Voix d'équipe sans proximité, options de partie pour l'hôte, menu de test
	- Corrections pour la version actuelle de PEAK (cordes, statues, mort)
	- Retire la dépendance à SoftDependencyFix et la compatibilité PEAK Unlimited
	- Installeur Windows

PvPEAK
========

1.1.0
========
Features:
	- Added localization with google translate. Sorry if it's bad.

Bugfixes:
	- Fixed zombies being added to teams
	- Fixed dying too recently allowing the rest of your team to escape

0.1.0
========
First release