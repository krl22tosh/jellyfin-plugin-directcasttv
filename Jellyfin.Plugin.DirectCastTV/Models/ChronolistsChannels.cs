using System.Collections.Generic;

namespace Jellyfin.Plugin.DirectCastTV.Models;

/// <summary>
/// Pre-built channels mirroring all 18 universes from https://chronolists.com/
/// Uses live watch-order sync via ChronolistsOrderService (in-universe viewing order, NOT release date).
/// </summary>
public static class ChronolistsChannels
{
    public static List<VirtualChannelConfig> BuildAll() => new()
    {
        new() {
            Id = "chrono_mcu", ChannelNumber = "800", Name = "Chrono: Marvel Cinematic Universe",
            ChronolistsSlug = "mcu",
            IncludeItemTypes = "Movie,Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Iron Man,The Incredible Hulk,Thor,Captain America,The Avengers,Avengers,Guardians of the Galaxy,Ant-Man,Doctor Strange,Spider-Man,Black Panther,Captain Marvel,Black Widow,Shang-Chi,Eternals,Agent Carter,Agents of S.H.I.E.L.D.,Daredevil,Jessica Jones,Luke Cage,Iron Fist,The Defenders,The Punisher,WandaVision,Falcon and the Winter Soldier,Loki,What If,Hawkeye,Moon Knight,Ms. Marvel,She-Hulk,Secret Invasion,Echo,Agatha All Along,Deadpool & Wolverine,Thunderbolts",
            LogoColor = "#e11d48"
        },
        new() {
            Id = "chrono_startrek", ChannelNumber = "801", Name = "Chrono: Star Trek",
            ChronolistsSlug = "star-trek",
            IncludeItemTypes = "Movie,Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Star Trek",
            LogoColor = "#0284c7"
        },
        new() {
            Id = "chrono_starwars", ChannelNumber = "802", Name = "Chrono: Star Wars",
            ChronolistsSlug = "star-wars",
            IncludeItemTypes = "Movie,Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Star Wars,The Clone Wars,The Bad Batch,Andor,Obi-Wan Kenobi,Rebels,The Mandalorian,The Book of Boba Fett,Ahsoka,The Acolyte,Skeleton Crew,Rogue One,Solo: A Star Wars Story",
            LogoColor = "#1d4ed8"
        },
        new() {
            Id = "chrono_doctorwho", ChannelNumber = "803", Name = "Chrono: Doctor Who",
            ChronolistsSlug = "doctor-who",
            IncludeItemTypes = "Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Doctor Who,Torchwood,Sarah Jane Adventures",
            LogoColor = "#1e40af"
        },
        new() {
            Id = "chrono_arrowverse", ChannelNumber = "804", Name = "Chrono: DC Arrowverse",
            ChronolistsSlug = "dctv",
            IncludeItemTypes = "Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Arrow,The Flash,Supergirl,Legends of Tomorrow,Batwoman,Black Lightning,Constantine,Superman & Lois",
            LogoColor = "#16a34a"
        },
        new() {
            Id = "chrono_stargate", ChannelNumber = "805", Name = "Chrono: Stargate",
            ChronolistsSlug = "stargate",
            IncludeItemTypes = "Movie,Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Stargate",
            LogoColor = "#0891b2"
        },
        new() {
            Id = "chrono_buffy", ChannelNumber = "806", Name = "Chrono: Buffy & Angel",
            ChronolistsSlug = "buffy",
            IncludeItemTypes = "Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Buffy the Vampire Slayer,Angel",
            LogoColor = "#7c3aed"
        },
        new() {
            Id = "chrono_dceu", ChannelNumber = "807", Name = "Chrono: DC Extended Universe",
            ChronolistsSlug = "dceu",
            IncludeItemTypes = "Movie,Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Man of Steel,Batman v Superman,Suicide Squad,Wonder Woman,Justice League,Aquaman,Shazam,Birds of Prey,The Suicide Squad,Peacemaker,Black Adam,The Flash,Blue Beetle",
            LogoColor = "#334155"
        },
        new() {
            Id = "chrono_chicago", ChannelNumber = "808", Name = "Chrono: Chicago",
            ChronolistsSlug = "chicago",
            IncludeItemTypes = "Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Chicago Fire,Chicago P.D.,Chicago Med,Chicago Justice",
            LogoColor = "#dc2626"
        },
        new() {
            Id = "chrono_bsg", ChannelNumber = "809", Name = "Chrono: Battlestar Galactica",
            ChronolistsSlug = "bsg",
            IncludeItemTypes = "Movie,Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Battlestar Galactica,Caprica",
            LogoColor = "#475569"
        },
        new() {
            Id = "chrono_twd", ChannelNumber = "810", Name = "Chrono: The Walking Dead",
            ChronolistsSlug = "walking-dead",
            IncludeItemTypes = "Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "The Walking Dead,Fear the Walking Dead,World Beyond,Dead City,Daryl Dixon,The Ones Who Live",
            LogoColor = "#4d7c0f"
        },
        new() {
            Id = "chrono_harrypotter", ChannelNumber = "811", Name = "Chrono: Harry Potter",
            ChronolistsSlug = "harry-potter",
            IncludeItemTypes = "Movie", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Harry Potter,Fantastic Beasts",
            LogoColor = "#b45309"
        },
        new() {
            Id = "chrono_xmen_a", ChannelNumber = "812", Name = "Chrono: X-Men Timeline A",
            ChronolistsSlug = "xmen-a",
            IncludeItemTypes = "Movie", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "X-Men: First Class,X-Men Origins: Wolverine,X-Men,X2,The Last Stand,The Wolverine,Days of Future Past",
            LogoColor = "#ca8a04"
        },
        new() {
            Id = "chrono_xmen_b", ChannelNumber = "813", Name = "Chrono: X-Men Timeline B",
            ChronolistsSlug = "xmen-b",
            IncludeItemTypes = "Movie", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "X-Men: First Class,Days of Future Past,Apocalypse,Dark Phoenix,Deadpool,New Mutants,Logan",
            LogoColor = "#2563eb"
        },
        new() {
            Id = "chrono_underworld", ChannelNumber = "814", Name = "Chrono: Underworld",
            ChronolistsSlug = "underworld",
            IncludeItemTypes = "Movie", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Underworld",
            LogoColor = "#1e293b"
        },
        new() {
            Id = "chrono_mi", ChannelNumber = "815", Name = "Chrono: Mission: Impossible",
            ChronolistsSlug = "mi",
            IncludeItemTypes = "Movie", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Mission: Impossible",
            LogoColor = "#ea580c"
        },
        new() {
            Id = "chrono_pokemon", ChannelNumber = "816", Name = "Chrono: Pokémon",
            ChronolistsSlug = "pokemon",
            IncludeItemTypes = "Movie,Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Pokémon,Pokemon",
            LogoColor = "#eab308"
        },
        new() {
            Id = "chrono_doomsday", ChannelNumber = "817", Name = "Chrono: Road to Avengers: Doomsday",
            ChronolistsSlug = "avengers-doomsday",
            IncludeItemTypes = "Movie,Episode", SortOrder = "Chronolists", ShuffleDeterministic = false,
            KeywordFilter = "Fantastic Four,Avengers,Captain America,Thunderbolts,Loki,Doctor Strange,Spider-Man: No Way Home,Deadpool & Wolverine,Ant-Man and the Wasp: Quantumania,The Marvels,Shang-Chi,Black Panther: Wakanda Forever",
            LogoColor = "#15803d"
        }
    };
}
