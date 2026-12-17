using System.Security.Cryptography;

namespace SecretSanta.Domain;

// The link identifies a draw. Membership is always checked against the signed-in user's events.
public static class EventLinks
{
    private static readonly string[] Moods = Read("""
        merry jolly happy bright tiny little lucky sleepy
        dancing singing laughing smiling cozy bashful bouncy gentle
        busy brave clever curious dashing eager fancy friendly
        giddy gleeful grinning joyful kind lively lovely magic
        mighty nimble playful proud quick quiet rosy silly
        snug speedy sweet swift twinkly wild witty woolly
        cheery daring fuzzy jaunty peppy plucky shy spry
        loud fluffy cuddly festive zippy chirpy cheeky sneaky
        """);

    private static readonly string[] Visitors = Read("""
        elf fox bear robin bunny deer owl penguin
        reindeer santa snowman angel drummer baker maker caroler
        badger hare mouse cat pup moose squirrel otter
        seal puffin finch wolf lynx raven dove wren
        sparrow goose swan duck pony colt donkey lamb
        fawn kitten puppy cub stoat hedgehog panda husky
        dancer comet cupid dasher prancer vixen rudolph blitzen
        wizard fairy sprite gnome prince scout toymaker yeti
        """);

    private static readonly string[] Themes = Read("""
        snowy frosty icy misty starry silver winter polar
        cocoa cookie ginger candy sugar honey toffee mint
        apple plum berry nutmeg clove spice maple pudding
        holly pine cedar spruce willow fir birch ivy
        mistletoe wreath ribbon tinsel bauble lantern candle bell
        moonlit starlit snowfall frozen velvet crystal golden pearl
        ruby scarlet white red green blue jade amber
        yule noel jingle sleigh gift star snow north
        """);

    private static readonly string[] Places = Read("""
        lodge cabin cottage castle manor house barn inn
        hill peak ridge pass cliff summit mountain valley
        lake pond river creek spring falls shore bay
        harbor island cove beach pier port point bridge
        wood grove forest glen meadow field park garden
        village town square market fair station lane road
        tower hall gate palace mill farm ranch stable
        camp chalet nest fort bakery workshop post court
        """);

    private static string[] Read(string words) =>
        words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();

    public static long Capacity => (long)Moods.Length * Visitors.Length * Themes.Length * Places.Length;

    private static string Pick(string[] words) => words[RandomNumberGenerator.GetInt32(words.Length)];
    public static string Generate() => $"{Pick(Moods)}-{Pick(Visitors)}-at-{Pick(Themes)}-{Pick(Places)}";
    public static string MatchPath(string slug) => $"/s/{slug}";
}
