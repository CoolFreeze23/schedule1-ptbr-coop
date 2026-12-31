using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace S1CoopTalk
{
    /// <summary>What can be drawn. Words travel as their number, so both players read them in their own language.</summary>
    public static class DrawWords
    {
        // Wrong answers come from the same group, so each group has to be big enough and close enough in meaning.
        private static readonly (string en, string pt)[][] Groups =
        {
            new[]
            {
                ("Capybara", "Capivara"), ("Cat", "Gato"), ("Dog", "Cachorro"), ("Sloth", "Preguiça"), ("Toucan", "Tucano"), ("Snake", "Cobra"),
                ("Shark", "Tubarão"), ("Octopus", "Polvo"), ("Penguin", "Pinguim"), ("Elephant", "Elefante"), ("Giraffe", "Girafa"), ("Turtle", "Tartaruga"),
                ("Rabbit", "Coelho"), ("Frog", "Sapo"), ("Pig", "Porco"), ("Cow", "Vaca"), ("Chicken", "Galinha"), ("Bat", "Morcego"),
                ("Crab", "Caranguejo"), ("Butterfly", "Borboleta"), ("Spider", "Aranha"), ("Snail", "Caracol"), ("Alligator", "Jacaré"), ("Bee", "Abelha"),
            },
            new[]
            {
                ("Pizza", "Pizza"), ("Taco", "Taco"), ("Hamburger", "Hambúrguer"), ("Hot dog", "Cachorro-quente"), ("Ice cream", "Sorvete"), ("Pineapple", "Abacaxi"),
                ("Banana", "Banana"), ("Watermelon", "Melancia"), ("Popcorn", "Pipoca"), ("Barbecue", "Churrasco"), ("Fried egg", "Ovo frito"), ("Coffee", "Café"),
                ("Cheese", "Queijo"), ("Açaí bowl", "Açaí"), ("Birthday cake", "Bolo de aniversário"), ("Coconut", "Coco"), ("Carrot", "Cenoura"), ("Corn on the cob", "Milho"),
                ("Donut", "Rosquinha"), ("Lollipop", "Pirulito"), ("French fries", "Batata frita"), ("Sushi", "Sushi"),
            },
            new[]
            {
                ("Police car", "Viatura"), ("Skateboard", "Skate"), ("Spray can", "Lata de spray"), ("Trash can", "Lata de lixo"), ("Cash machine", "Caixa eletrônico"), ("Stack of cash", "Maço de dinheiro"),
                ("Plant pot", "Vaso de planta"), ("Watering can", "Regador"), ("Backpack", "Mochila"), ("Handcuffs", "Algemas"), ("Slot machine", "Caça-níquel"), ("Safe", "Cofre"),
                ("Camper van", "Trailer"), ("Forklift", "Empilhadeira"), ("Baseball bat", "Taco de beisebol"), ("Briefcase", "Maleta"), ("Dumpster", "Caçamba"), ("Street lamp", "Poste"),
            },
            new[]
            {
                ("Police officer", "Policial"), ("Cowboy", "Caubói"), ("Chef", "Chef de cozinha"), ("Pirate", "Pirata"), ("Clown", "Palhaço"), ("Astronaut", "Astronauta"),
                ("Baby", "Bebê"), ("Surfer", "Surfista"), ("Robot", "Robô"), ("Ghost", "Fantasma"), ("Zombie", "Zumbi"), ("Mermaid", "Sereia"),
                ("Vampire", "Vampiro"), ("Snowman", "Boneco de neve"), ("Santa Claus", "Papai Noel"), ("Alien", "Alienígena"), ("Ninja", "Ninja"),
            },
            new[]
            {
                ("Umbrella", "Guarda-chuva"), ("Glasses", "Óculos"), ("Toothbrush", "Escova de dente"), ("Scissors", "Tesoura"), ("Key", "Chave"), ("Light bulb", "Lâmpada"),
                ("Chair", "Cadeira"), ("Bed", "Cama"), ("Toilet", "Privada"), ("Shower", "Chuveiro"), ("Fan", "Ventilador"), ("Fridge", "Geladeira"),
                ("Television", "Televisão"), ("Phone", "Celular"), ("Headphones", "Fone de ouvido"), ("Guitar", "Violão"), ("Flip-flops", "Chinelo"), ("Hat", "Chapéu"),
                ("Candle", "Vela"), ("Clock", "Relógio"), ("Ladder", "Escada"), ("Hammer", "Martelo"),
            },
            new[]
            {
                ("Beach", "Praia"), ("Volcano", "Vulcão"), ("Rainbow", "Arco-íris"), ("Island", "Ilha"), ("Castle", "Castelo"), ("Bridge", "Ponte"),
                ("Mountain", "Montanha"), ("Lightning", "Raio"), ("Moon", "Lua"), ("Cactus", "Cacto"), ("Palm tree", "Coqueiro"), ("Campfire", "Fogueira"),
                ("Waterfall", "Cachoeira"), ("Lighthouse", "Farol"), ("Ferris wheel", "Roda-gigante"), ("Church", "Igreja"),
            },
            new[]
            {
                ("Bicycle", "Bicicleta"), ("Airplane", "Avião"), ("Helicopter", "Helicóptero"), ("Rocket", "Foguete"), ("Sailboat", "Barco a vela"), ("Bus", "Ônibus"),
                ("Train", "Trem"), ("Motorcycle", "Moto"), ("Tractor", "Trator"), ("Hot air balloon", "Balão"), ("Submarine", "Submarino"), ("Ambulance", "Ambulância"),
            },
        };

        private static readonly List<(string en, string pt, int group)> All = Gather();

        public static int Count => All.Count;

        /// <summary>Equal on both sides when both have the same list.</summary>
        public static int Stamp { get; } = Sum();

        private static List<(string, string, int)> Gather()
        {
            var all = new List<(string, string, int)>();
            for (int g = 0; g < Groups.Length; g++)
                foreach ((string en, string pt) in Groups[g])
                    all.Add((en, pt, g));
            return all;
        }

        private static int Sum()
        {
            int sum = All.Count;
            foreach ((string en, string pt, int group) w in All)
                foreach (char c in w.en)
                    sum = unchecked(sum * 31 + c);
            return sum;
        }

        public static bool Has(int word) => word >= 0 && word < All.Count;

        public static string Show(int word) => Has(word) ? Text.Pick(All[word].en, All[word].pt) : "?";

        /// <summary>A word that was not drawn yet and three others from its group, all mixed.</summary>
        public static int Choose(HashSet<int> used, out int[] choices)
        {
            var free = new List<int>();
            for (int i = 0; i < All.Count; i++)
                if (!used.Contains(i))
                    free.Add(i);
            if (free.Count == 0)
            {
                used.Clear();
                return Choose(used, out choices);
            }
            int word = free[UnityEngine.Random.Range(0, free.Count)];
            var others = new List<int>();
            for (int i = 0; i < All.Count; i++)
                if (i != word && All[i].group == All[word].group)
                    others.Add(i);
            choices = new int[4];
            int place = UnityEngine.Random.Range(0, choices.Length);
            for (int i = 0; i < choices.Length; i++)
            {
                if (i == place)
                {
                    choices[i] = word;
                    continue;
                }
                int n = UnityEngine.Random.Range(0, others.Count);
                choices[i] = others[n];
                others.RemoveAt(n);
            }
            return word;
        }

        /// <summary>The line of chat names the word, in either language and with or without accents.</summary>
        public static bool Names(string line, int word)
        {
            string said = " " + Plain(line) + " ";
            return Has(word) && (said.Contains(" " + Plain(All[word].en) + " ") || said.Contains(" " + Plain(All[word].pt) + " "));
        }

        // The game's runtime comes without language data, so Normalize leaves the accents where they are.
        private const string Accented = "áàâãäåéèêëíìîïóòôõöúùûüçñÁÀÂÃÄÅÉÈÊËÍÌÎÏÓÒÔÕÖÚÙÛÜÇÑ", Bare = "aaaaaaeeeeiiiiooooouuuucnaaaaaaeeeeiiiiooooouuuucn";

        private static string Plain(string text)
        {
            var plain = new StringBuilder();
            foreach (char c in text)
            {
                int accented = Accented.IndexOf(c);
                if (accented >= 0)
                    plain.Append(Bare[accented]);
                else if (char.IsLetterOrDigit(c))
                    plain.Append(char.ToLowerInvariant(c));
                else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    plain.Append(' ');
            }
            return string.Join(" ", plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
