using MelonLoader;

namespace S1CoopTalk
{
    /// <summary>Every feature of the mod in the order it runs.</summary>
    public static class Features
    {
        public static void Install(MelonPreferences_Category prefs)
        {
            Keys.Install(prefs);
            Parts.Begin(prefs);
            Parts.AddShared("Block", Block.Install);
            Parts.AddShared("Peers", null, Peers.Tick);
            Parts.AddShared("Link", Link.Install, Link.Tick, Link.Reset);
            Parts.AddShared("Mail", Mail.Install, Mail.Tick, Mail.Reset);
            Parts.AddShared("Claims", Claims.Install, Claims.Tick, Claims.Reset);
            Parts.AddShared("Bag", null, Bag.Tick, Bag.Reset);
            Parts.AddShared("Write", null, Write.Tick, Write.Reset);
            Parts.AddShared("SelfView", SelfView.Install, SelfView.Tick, SelfView.Stop);
            Parts.AddShared("Score", Score.Install, null, Score.Reset);
            Parts.AddShared("Give", Give.Install, Give.Tick, Give.Reset);
            Parts.AddShared("JobScan", JobScan.Install, JobScan.Tick, JobScan.Reset);
            Parts.Add("QuickMenu", "Quick menu", "Round menu with short messages, gestures and the other features.", QuickMenu.Install);
            Parts.Add("Emotes", "Gestures and dances", "Gestures your partner sees, dancing together and high fives.", Emotes.Install, Emotes.Tick, Emotes.Reset);
            Parts.Add("DrawGame", "Draw and guess", "One paints a secret word on a wall, the other one guesses.", DrawGame.Install, DrawGame.Tick, DrawGame.Reset);
            Parts.Add("Pong", "Pong for two", "Pong against each other, from anywhere.", Pong.Install, Pong.Tick, Pong.Reset);
            Parts.Add("Deals", "Who takes which deal", "Shows who delivers what in the journal, on the map, the compass and the screen.", Deals.Install, Deals.Tick, Deals.Reset);
            Parts.Add("Replies", "Answering messages together", "Shows who is answering a customer and what was agreed.", Replies.Install, Replies.Tick, Replies.Reset);
            Parts.AddShared("AskHost", AskHost.Install, null, AskHost.Reset);
            Parts.Add("Shopping", "Shopping list", "One shopping list for everybody, ticked off by itself when somebody buys.", Shopping.Install, Shopping.Tick, Shopping.Reset);
            Parts.Add("Gifts", "Hidden gifts", "Hide something in a dead drop for your partner to find.", Gifts.Install, Gifts.Tick, Gifts.Reset);
            Parts.Add("ShelfLog", "Storage changes", "Shows who last moved what on a shelf, and price changes.", ShelfLog.Install, ShelfLog.Tick, ShelfLog.Reset);
            Parts.Add("Photos", "Photos and diary", "Taking photos together, and a diary page at the end of every day.", Photos.Install, Photos.Tick, Photos.Reset);
            if (Parts.Has("Photos"))
                Parts.AddShared("Diary", Diary.Install, Diary.Tick, Diary.Reset);
            Parts.Add("Poster", "Wanted posters", "A wanted poster whenever a player gets arrested.", Poster.Install, Poster.Tick, Poster.Reset);
            if (Parts.Has("Photos") || Parts.Has("Poster"))
            {
                Parts.AddShared("Album", Album.Install, Album.Tick, Album.Reset);
                Parts.AddShared("WallPictures", WallPictures.Install, WallPictures.Tick, WallPictures.Reset);
            }
            Parts.Add("Station", "Helping at a station", "Fill up the station your partner works at and carry off what is done.", Station.Install, Station.Tick, Station.Reset);
            Parts.Add("Radio", "Car radio", "Music in your own cars with the songs of the jukebox. The passenger picks them and can make the car bounce.", Radio.Install, Radio.Tick, Radio.Reset);
            Parts.Add("SaveCopy", "Save copy", "Sends a copy of the world to your partner, so either of you can host it.", SaveCopy.Install, SaveCopy.Tick, SaveCopy.Reset);
            Parts.Add("Jobs", "Jobs", "A notebook page with everything that is ready or stuck in your places, and who takes care of it.", Jobs.Install, Jobs.Tick, Jobs.Reset);
            Parts.Add("Night", "Shall we sleep?", "Ask the others to bed, see what the night costs, and leave the game for a moment without holding it up.", Night.Install, Night.Tick, Night.Reset);
            Parts.Add("Challenges", "Challenges", "Challenge your partner: most deals, most cash or a race, for fun, cash or a silly hat.", Challenges.Install, Challenges.Tick, Challenges.Reset);
            Parts.Add("Tasting", "Mystery mix", "Let your partner try a mix and guess its effects.", Tasting.Install, Tasting.Tick, Tasting.Reset);
        }

        public static void OnSceneChanged()
        {
            Prompt.Reset();
            Side.Reset();
            Wheel.Close();
            Panel.Close();
            Parts.Reset();
            Peers.Reset();
            Store.Reset();
        }

        public static void Tick(bool inGame)
        {
            try
            {
                if (!inGame)
                    return;
                Store.Tick();
                Prompt.Tick();
                QuickMenu.Tick();
                Wheel.Tick();
                Panel.Tick();
                Parts.Tick();
            }
            finally
            {
                Block.Apply();
            }
        }
    }
}
