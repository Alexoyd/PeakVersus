# Changelog

PEAK Versus 0.3.1
========
	- Pistolet farceur : en main, il pointait vers son porteur (on voyait le bouchon en gros plan, à cause de la sarbacane du jeu sur laquelle il est construit). Il a maintenant une taille de vrai pistolet et suit le regard de celui qui le tient. Les tirs partent de son bouchon, devant
	- Pistolet farceur : sa propre miniature dans les emplacements d'objets et la roue du sac, à la place de celle de la sarbacane
	- Lanceur 2.1.1 : quand une mise à jour attend, le gros bouton montre une autre photo de Ganach ; il reprend la photo habituelle pour « Jouer »
	- Mission secrète : une fois réussie, elle reste affichée en vert et cochée, avec ses +2 pts, jusqu'au biome suivant

PEAK Versus 0.3.0
========
	- Options de l'hôte (F6), nouvel onglet « Fonctionnalités » : l'hôte coche ou décoche l'arène de duel, la tour rocheuse, le raccourci, le pistolet farceur, la trappe (et la trappe au-dessus du vide), le rocher, la dynamite et le décor qu'elle casse, la pioche, la corde d'encordement, l'œil du guide, le retour au dernier feu et le spectateur limité aux coéquipiers. Tout est coché par défaut sauf la pioche. Les réglages de l'hôte restent enregistrés d'une session à l'autre
	- Fenêtre F6 rangée en trois onglets : Partie, Fonctionnalités, Mes touches
	- Nouveau look du lanceur (2.1.0) : ciel de crépuscule avec deux sommets et deux drapeaux face à face, cartes arrondies, interrupteurs, barres de défilement sombres. Le gros bouton porte la tête de Ganach, qui a exigé des boutons
	- Trappe de branches (boutique, 2 pts) : un plancher de branches posé devant soi, au sol ou au-dessus d'un vide de 4 m au plus. Il tient pour son équipe (qui le voit un peu plus vert, avec une étiquette) et cède sous un adversaire : chute et culbute, jamais mortelle. 2 trappes par équipe
	- Rocher à poser (boutique, 3 pts) : fait tomber devant soi un gros rocher du biome pour barrer le passage à l'autre équipe. Il s'effrite au bout de 4 minutes. 2 rochers par équipe, jamais près d'un feu
	- Dynamite (boutique, 3 pts) : la dynamite du jeu fait maintenant sauter le décor. Rochers isolés, arbres et éléments du décor (jusqu'à 7 m de large) volent en éclats autour de l'explosion, chez tous les joueurs ; elle détruit aussi les rochers posés et les trappes. La montagne elle-même ne bouge pas
	- Pioche (désactivée par défaut, à cocher par l'hôte dans F6) : taille une marche dans une paroi raide, 6 marches par pioche

PEAK Versus 0.2.0
========
	- Nouveau lanceur avec une vraie fenêtre (remplace l'installeur en terminal) : il vérifie les mises à jour à chaque ouverture (le gros bouton devient « Mettre à jour », puis « Jouer »), se met à jour lui-même, ne télécharge que les fichiers du mod qui ont changé, affiche les nouveautés, lance PEAK, coupe ou réactive les mods, et pose une icône sur le bureau
	- Module optionnel dans le lanceur : le biome Thunderfen (takoyaki) et PLL Library, téléchargés depuis Thunderstore. Demande DirectX 11 (option de lancement -force-d3d11)
	- Nouvel objet en boutique : le Raccourci (1 pt), qui téléporte au prochain feu de camp. Essayez-le
	- Pistolet farceur (boutique, 4 pts, ou valises de la tour) : 3 tirs, chacun à pile ou face entre un bouchon (une poussée à distance) et de la glu (5 s collé, le temps de doubler ou de fouiller le sac). Ne blesse jamais. Modèle 3D et texture faits pour le mod (bois, cordes, bouchon)
	- Plus de game over : si les quatre joueurs tombent, tout le monde se relève au dernier feu allumé pour recommencer le biome, avec −2 pts par joueur
	- Un joueur mort ne regarde que ses coéquipiers tant que l'un d'eux est debout (fini l'espionnage des adversaires en fantôme). Si toute son équipe est tombée, il peut regarder les adversaires
	- Œil du guide, objet très rare (valises de la tour, victoire en duel) : 5 secondes d'écran assombri avec le début du chemin le plus simple vers le prochain feu en lumière. 3 utilisations
	- Corde d'encordement : corde en main, [H] près d'un coéquipier pour vous attacher (environ 13 m). Celui qui tombe est retenu par l'autre, qui porte son poids (comme un joueur sur le dos) et paie en endurance selon sa position : peu sur une plateforme, énormément sur une paroi (environ 5 s de barre en grimpant avec son coéquipier pendu). Il peut le hisser. À court d'endurance, il est entraîné. [H] à nouveau pour se détacher et récupérer la corde
	- Événement de biome : chaque biome tire au sort une arène de duel ou une tour rocheuse
	- Tour rocheuse : des rochers du biome empilés hors du chemin, avec un halo doré, une ligne de pitons pour grimper vite et, au sommet, 3 ou 4 valises dorées remplies d'objets rares (jusqu'à 2 par valise). Pas de trêve : on peut s'y faire pousser
	- Arène de duel : quand le biome la tire, signalée par un halo rouge. Dans l'arène, on défie un adversaire (même loin) : s'il accepte, tout le monde est amené à l'arène et la course est en pause (jauges et brume figées). Premier à 3 frags au pistolet de duel, manches avec retour aux plots et compte à rebours. Le gagnant repart avec un objet rare, le perdant avec une sucette, puis chacun revient à sa place. Un en-cas récompense le détour
	- Nouvelles touches réglables : accepter (Y) et refuser (N) un duel
	- Reliques réparées : seules celles du premier biome apparaissaient. Les suivantes étaient placées avant que le jeu ne charge le biome, et ne trouvaient aucun sol. Elles sont maintenant posées quelques secondes après l'allumage du feu
	- Numéro de version de PEAK Versus affiché en bas à droite de l'écran, et à côté de chaque joueur dans la liste des équipes de l'hôte
	- Contrôle de version : l'hôte refuse un joueur qui n'a pas le mod ou pas la même version. Un joueur qui rejoint un hôte d'une autre version repart de lui-même. Les deux voient un message avec les versions en cause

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