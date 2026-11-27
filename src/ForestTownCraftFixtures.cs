namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const string NativeShortTownShelf = "environment/housing/Shelf Short";
        const string NativeTownBookshelf = "environment/housing/Bookshelf";
        const string NativeTownAssemblyDeck = "environment/crafting/Assembly Deck";

        static TownStation[] StockCarpentryFixtures() => new[]
        {
            StockTownStation("Carpentry Shelf (Lower)", NativeShortTownShelf, -5.358337f, 7.164002f, 2.614609f, 232.16199f),
            StockTownStation("Carpentry Shelf (Upper)", NativeShortTownShelf, 5.785645f, 9.824356f, -1.492393f, 229.76800f),
            StockTownStation("Carpentry Bookshelf (Left)", NativeTownBookshelf, .019653f, 7.162720f, -3.159393f, 50.63272f),
            StockTownStation("Carpentry Bookshelf (Right)", NativeTownBookshelf, 1.672668f, 7.162720f, -5.174393f, 50.63272f),
        };

        static TownStation[] StockCraftingFixtures() => new[]
        {
            StockTownStation("Crafting Shelf (West)", NativeShortTownShelf, .042969f, 4.586792f, .750336f, 269.46308f),
            StockTownStation("Crafting Shelf (East)", NativeShortTownShelf, 4.173950f, 4.586792f, .750336f, 90f),
            StockTownStation("Backpack Assembly Deck (South)", NativeTownAssemblyDeck, 3.722778f, 4.602433f, -3.177657f, 270f),
            StockTownStation("Backpack Assembly Deck (North)", NativeTownAssemblyDeck, 3.722778f, 4.602433f, -1.291625f, 270f),
        };
    }
}
