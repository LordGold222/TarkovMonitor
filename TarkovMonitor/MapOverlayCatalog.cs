namespace TarkovMonitor;

internal sealed record MapOverlayDefinition(
    string Key,
    string DisplayName,
    string AssetUrl,
    double ScaleX,
    double MarginX,
    double ScaleY,
    double MarginY,
    int CoordinateRotation,
    double[][] Bounds,
    string[] Aliases,
    string? BaseSvgLayer = null,
    double[]? HeightRange = null,
    MapOverlayLayerDefinition[]? Layers = null,
    string? BaseTileTemplate = null,
    int TileSize = 256,
    bool PositionCalibrated = true);

internal sealed record MapOverlayLayerDefinition(
    string Name,
    string? SvgLayer,
    string? TileTemplate,
    bool ShowBase,
    MapOverlayExtent[] Extents);

internal sealed record MapOverlayExtent(double MinimumHeight, double MaximumHeight, double[][][]? Bounds = null);

internal static class MapOverlayCatalog
{
    private static readonly MapOverlayDefinition[] Definitions =
    {
        Map("streets-of-tarkov", "Streets of Tarkov", "https://assets.tarkov.dev/maps/svg/StreetsOfTarkov.svg", .38, 0, .38, 0, 180, 323, -295, -280, 532,
            baseSvgLayer: "Ground_Level", heightRange: H(-6, 10), layers: new[] {
                Layer("Underground", "Underground_Level", E(-10000, -6)),
                Layer("2nd Floor", "Second_Floor", E(10, 15)),
                Layer("3rd Floor", "Third_Floor", E(15, 20)),
                Layer("4th Floor", "Fourth_Floor", E(20, 25)),
                Layer("5th Floor", "Fifth_Floor", E(25, 10000)) }),
        Map("ground-zero", "Ground Zero", "https://assets.tarkov.dev/maps/svg/GroundZero.svg", .524, 167.3, .524, 65.1, 180, 249, -124, -99, 364,
            aliases: new[] { "ground-zero-21" }, baseSvgLayer: "Ground_Level", heightRange: H(-1000, 28), layers: new[] {
                Layer("Garage", "Underground_Level", E(-1000, 21, B(117,-100,43,190), B(143,49,117,80))),
                Layer("2nd Floor", "Second_Floor", E(28, 32.3), E(26,31,B(98,216,91,228))),
                Layer("3rd Floor", "Third_Floor", E(32.3,1000)) }),
        Map("customs", "Customs", "https://assets.tarkov.dev/maps/svg/Customs.svg", .239, 168.65, .239, 136.35, 180, 698, -307, -372, 237,
            baseSvgLayer: "Ground_Level", layers: new[] {
                Layer("Underground", "Underground_Level", E(-1000,.5,B(635,-137,620,-125),B(473,-122,458,-110),B(219,-158,193,-137))),
                Layer("2nd Floor", "Second_Floor", E(2.7,7.9,B(243,190,165,125),B(116,-83,72,-170),B(279,-79,246,-1.4))),
                Layer("3rd Floor", "Third_Floor", E(5.7,1000,B(243,190,165,125))) }),
        Map("factory", "Factory", "https://assets.tarkov.dev/maps/svg/Factory.svg", 1.629, 119.9, 1.629, 139.3, 90, 77, -64.5, -65.5, 67.4,
            aliases: new[] { "night-factory" }, baseSvgLayer: "Ground_Floor", heightRange: H(-1,3), layers: new[] {
                Layer("Tunnels", "Basement", E(-10000,-1)),
                Layer("2nd Floor", "Second_Floor", E(3,6)),
                Layer("3rd Floor", "Third_Floor", E(6,10000)) }),
        Map("interchange", "Interchange", "https://assets.tarkov.dev/maps/svg/Interchange.svg", .265, 150.6, .265, 134.6, 180, 598, -442, -433, 426,
            baseSvgLayer: "Ground_Level", layers: new[] {
                Layer("2nd Floor", "First_Floor", E(25,34,B(120,218,-222,-327)), showBase:true),
                Layer("3rd Floor", "Second_Floor", E(34,1000,B(120,218,-222,-327))) }),
        Map("the-lab", "The Lab", "https://tarkov.dev/maps/labs-2d.jpg", .575, 281.2, .575, 193.7, 270, -80, -477, -287, -193,
            aliases: new[] { "the-lab-dark" }, heightRange: H(-.9,3),
            baseTileTemplate: "https://assets.tarkov.dev/maps/labs_v4/1st/{z}/{x}/{y}.png", tileSize: 175,
            layers: new[] {
                TileLayer("Technical", "https://assets.tarkov.dev/maps/labs_v4/technical/{z}/{x}/{y}.png", E(-10000,-.9)),
                TileLayer("Second Level", "https://assets.tarkov.dev/maps/labs_v4/2nd/{z}/{x}/{y}.png", E(3,10000,B(-101,-422,-271,-270))) }),
        Map("the-labyrinth", "The Labyrinth", "https://tarkov.dev/maps/labyrinth-2d.jpg", 2.115, 85.5, 2.115, 128, 270, -52, -37, 53, 76),
        Map("lighthouse", "Lighthouse", "https://assets.tarkov.dev/maps/svg/Lighthouse.svg", .2, 0, .2, 0, 180, 515, -998, -545, 725),
        Map("reserve", "Reserve", "https://assets.tarkov.dev/maps/svg/Reserve.svg", .395, 122, .395, 137.65, 180, 289, -293, -303, 244,
            baseSvgLayer: "Ground_Level", layers: new[] {
                Layer("Bunkers", "Bunkers", E(-10000,-7.27,B(128,-208,18,-33),B(-46,-42,-176,127))),
                Layer("2nd Floor", null, E(-3.5,-.64,B(-77,26,-177,106),B(-104,-37,-177,5))),
                Layer("3rd Floor", null, E(-.64,2.23,B(-77,26,-177,106))) }),
        Map("shoreline", "Shoreline", "https://assets.tarkov.dev/maps/svg/Shoreline.svg", .16, 83.2, .16, 111.1, 180, 504, -415, -1056, 618,
            baseSvgLayer: "Ground_Level", heightRange: H(-1000,-1), layers: new[] {
                Layer("Underground", "Underground_Level", E(-1000,-5,B(-137,-68,-237,-104),B(-234,-134,-268,-163))),
                Layer("2nd Floor", "Second_Floor", E(-1,2)),
                Layer("3rd Floor", "Third_Floor", E(2,1000)) }),
        Map("terminal", "Terminal", "https://assets.tarkov.dev/maps/svg/Terminal.svg", .2, 0, .2, 0, 180, 463, -580, -433, 475),
        Map("woods", "Woods", "https://assets.tarkov.dev/maps/svg/Woods.svg", .1855, 112.95, .1855, 167.85, 180, 646, -914, -761, 442),
        new(
            "icebreaker",
            "Icebreaker",
            "https://tarkov.dev/maps/icebreaker-2d.jpg",
            1, 0, 1, 0, 0,
            new[] { new[] { 0d, 0d }, new[] { 1d, 1d } },
            Array.Empty<string>(),
            null, null, null, null, 256,
            PositionCalibrated: false),
    };

    public static IReadOnlyList<MapOverlayDefinition> All => Definitions;

    public static MapOverlayDefinition? Find(string? mapKey)
    {
        if (string.IsNullOrWhiteSpace(mapKey))
        {
            return null;
        }

        return Definitions.FirstOrDefault(definition =>
            definition.Key.Equals(mapKey, StringComparison.OrdinalIgnoreCase) ||
            definition.Aliases.Contains(mapKey, StringComparer.OrdinalIgnoreCase));
    }

    private static MapOverlayDefinition Map(
        string key,
        string displayName,
        string assetUrl,
        double scaleX,
        double marginX,
        double scaleY,
        double marginY,
        int coordinateRotation,
        double firstX,
        double firstZ,
        double secondX,
        double secondZ,
        string[]? aliases = null,
        string? baseSvgLayer = null,
        double[]? heightRange = null,
        MapOverlayLayerDefinition[]? layers = null,
        string? baseTileTemplate = null,
        int tileSize = 256)
    {
        return new(
            key,
            displayName,
            assetUrl,
            scaleX,
            marginX,
            scaleY,
            marginY,
            coordinateRotation,
            new[] { new[] { firstX, firstZ }, new[] { secondX, secondZ } },
            aliases ?? Array.Empty<string>(),
            baseSvgLayer,
            heightRange,
            layers,
            baseTileTemplate,
            tileSize);
    }

    private static double[] H(double min, double max) => new[] { min, max };
    private static double[][] B(double x1, double z1, double x2, double z2) =>
        new[] { new[] { x1, z1 }, new[] { x2, z2 } };
    private static MapOverlayExtent E(double min, double max, params double[][][] bounds) =>
        new(min, max, bounds.Length == 0 ? null : bounds);
    private static MapOverlayLayerDefinition Layer(string name, string? svgLayer, params MapOverlayExtent[] extents) =>
        new(name, svgLayer, null, false, extents);
    private static MapOverlayLayerDefinition Layer(string name, string? svgLayer, MapOverlayExtent extent, bool showBase) =>
        new(name, svgLayer, null, showBase, new[] { extent });
    private static MapOverlayLayerDefinition TileLayer(string name, string tileTemplate, params MapOverlayExtent[] extents) =>
        new(name, null, tileTemplate, false, extents);
}
