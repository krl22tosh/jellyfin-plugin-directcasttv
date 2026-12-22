using System.Collections.Generic;

namespace Jellyfin.Plugin.DirectCastTV.Models;

/// <summary>
/// Pre-built recreation of all 61 user-requested ErsatzTV channels.
/// Each channel uses deterministic filtering (series/keyword, genre, year, episode, or recency)
/// and can be switched to any Jellyfin Collection or Playlist right in the UI.
/// </summary>
public static class DefaultChannels
{
    public static List<VirtualChannelConfig> BuildAll() => new()
    {
        new() { Id = "ch_01", ChannelNumber = "1",  Name = "Resident Evil",                  IncludeItemTypes = "Movie,Episode", KeywordFilter = "Resident Evil", LogoColor = "#b91c1c", RandomSeed = 101 },
        new() { Id = "ch_03", ChannelNumber = "3",  Name = "Simpsons",                       IncludeItemTypes = "Episode",       KeywordFilter = "The Simpsons,Simpsons", LogoColor = "#eab308", RandomSeed = 103 },
        new() { Id = "ch_04", ChannelNumber = "4",  Name = "Family Guy",                     IncludeItemTypes = "Episode",       KeywordFilter = "Family Guy", LogoColor = "#16a34a", RandomSeed = 104 },
        new() { Id = "ch_05", ChannelNumber = "5",  Name = "Comedy TV",                      IncludeItemTypes = "Episode",       GenreFilter = "Comedy", LogoColor = "#f59e0b", RandomSeed = 105 },
        new() { Id = "ch_06", ChannelNumber = "6",  Name = "Stargate",                       IncludeItemTypes = "Movie,Episode", KeywordFilter = "Stargate", LogoColor = "#0284c7", RandomSeed = 106 },
        new() { Id = "ch_07", ChannelNumber = "7",  Name = "Always Sunny",                   IncludeItemTypes = "Episode",       KeywordFilter = "It's Always Sunny,Always Sunny", LogoColor = "#ca8a04", RandomSeed = 107 },
        new() { Id = "ch_08", ChannelNumber = "8",  Name = "Cleveland Show",                 IncludeItemTypes = "Episode",       KeywordFilter = "Cleveland Show", LogoColor = "#ea580c", RandomSeed = 108 },
        new() { Id = "ch_09", ChannelNumber = "9",  Name = "South Park",                     IncludeItemTypes = "Episode,Movie", KeywordFilter = "South Park", LogoColor = "#dc2626", RandomSeed = 109 },
        new() { Id = "ch_10", ChannelNumber = "10", Name = "Super Hero",                     IncludeItemTypes = "Movie,Episode", KeywordFilter = "Superhero,Batman,Superman,Spider-Man,Avengers,X-Men,Justice League", LogoColor = "#2563eb", RandomSeed = 110 },
        new() { Id = "ch_11", ChannelNumber = "11", Name = "Rick and Morty",                 IncludeItemTypes = "Episode",       KeywordFilter = "Rick and Morty", LogoColor = "#06b6d4", RandomSeed = 111 },
        new() { Id = "ch_12", ChannelNumber = "12", Name = "Sci Fi TV",                      IncludeItemTypes = "Episode",       GenreFilter = "Science Fiction,Sci-Fi", LogoColor = "#0891b2", RandomSeed = 112 },
        new() { Id = "ch_13", ChannelNumber = "13", Name = "Star Wars",                      IncludeItemTypes = "Movie,Episode", KeywordFilter = "Star Wars,Mandalorian,Andor,Ahsoka,Clone Wars,Obi-Wan", LogoColor = "#1d4ed8", RandomSeed = 113 },
        new() { Id = "ch_14", ChannelNumber = "14", Name = "Futurama",                       IncludeItemTypes = "Episode,Movie", KeywordFilter = "Futurama", LogoColor = "#0d9488", RandomSeed = 114 },
        new() { Id = "ch_15", ChannelNumber = "15", Name = "Comedy Movies",                  IncludeItemTypes = "Movie",         GenreFilter = "Comedy", LogoColor = "#f59e0b", RandomSeed = 115 },
        new() { Id = "ch_16", ChannelNumber = "16", Name = "Marvel",                         IncludeItemTypes = "Movie,Episode", KeywordFilter = "Marvel,Avengers,Iron Man,Thor,Spider-Man,Captain America,Guardians,Loki,Deadpool", LogoColor = "#e11d48", RandomSeed = 116 },
        new() { Id = "ch_17", ChannelNumber = "17", Name = "AI Created",                     IncludeItemTypes = "Movie,Episode", SourceType = "Auto", KeywordFilter = "AI,Artificial Intelligence", LogoColor = "#7c3aed", RandomSeed = 117 },
        new() { Id = "ch_18", ChannelNumber = "18", Name = "D.C. Animated",                  IncludeItemTypes = "Movie,Episode", KeywordFilter = "Batman,Superman,Justice League,DC,Teen Titans,Harley Quinn,Young Justice", GenreFilter = "Animation", LogoColor = "#1e40af", RandomSeed = 118 },
        new() { Id = "ch_19", ChannelNumber = "19", Name = "Action TV",                      IncludeItemTypes = "Episode",       GenreFilter = "Action,Action & Adventure", LogoColor = "#ef4444", RandomSeed = 119 },
        new() { Id = "ch_20", ChannelNumber = "20", Name = "Fantasy",                        IncludeItemTypes = "Movie,Episode", GenreFilter = "Fantasy", LogoColor = "#9333ea", RandomSeed = 120 },
        new() { Id = "ch_21", ChannelNumber = "21", Name = "Prime Animation",                IncludeItemTypes = "Episode",       GenreFilter = "Animation", LogoColor = "#8b5cf6", RandomSeed = 121 },
        new() { Id = "ch_22", ChannelNumber = "22", Name = "Work Place Comedy",              IncludeItemTypes = "Episode",       KeywordFilter = "The Office,Parks and Recreation,Brooklyn Nine-Nine,Superstore,Workaholics,Silicon Valley,Scrubs", LogoColor = "#d97706", RandomSeed = 122 },
        new() { Id = "ch_23", ChannelNumber = "23", Name = "Aliens are real",                IncludeItemTypes = "Movie,Episode", KeywordFilter = "Alien,UFO,Extraterrestrial,X-Files,Ancient Aliens,Invasion", LogoColor = "#10b981", RandomSeed = 123 },
        new() { Id = "ch_24", ChannelNumber = "24", Name = "Apocalypse",                     IncludeItemTypes = "Movie,Episode", KeywordFilter = "Apocalypse,Post-Apocalyptic,Walking Dead,Fallout,Mad Max,Last of Us,Survival,Zomb", LogoColor = "#78350f", RandomSeed = 124 },
        new() { Id = "ch_25", ChannelNumber = "25", Name = "Documentary",                    IncludeItemTypes = "Movie,Episode", GenreFilter = "Documentary", LogoColor = "#0f766e", RandomSeed = 125 },
        new() { Id = "ch_26", ChannelNumber = "26", Name = "Space travel",                   IncludeItemTypes = "Movie,Episode", KeywordFilter = "Space,Interstellar,Mars,NASA,Star Trek,Expanse,Cosmos,Apollo,Galaxy", LogoColor = "#312e81", RandomSeed = 126 },
        new() { Id = "ch_27", ChannelNumber = "27", Name = "24/7 Documentary & Real Stories", IncludeItemTypes = "Movie,Episode", GenreFilter = "Documentary,History,Biography", LogoColor = "#115e59", RandomSeed = 127 },
        new() { Id = "ch_28", ChannelNumber = "28", Name = "80s-90s Action Movie",           IncludeItemTypes = "Movie",         GenreFilter = "Action", MinYear = 1980, MaxYear = 1999, LogoColor = "#db2777", RandomSeed = 128 },
        new() { Id = "ch_29", ChannelNumber = "29", Name = "Crime & Gritty Drama Network",   IncludeItemTypes = "Movie,Episode", GenreFilter = "Crime,Thriller", LogoColor = "#475569", RandomSeed = 129 },
        new() { Id = "ch_30", ChannelNumber = "30", Name = "Cult Classics & Midnight Cinema", IncludeItemTypes = "Movie",        GenreFilter = "Horror,Sci-Fi,Science Fiction,Fantasy", MaxYear = 1999, LogoColor = "#6d28d9", RandomSeed = 130 },
        new() { Id = "ch_31", ChannelNumber = "31", Name = "Cyber punk",                     IncludeItemTypes = "Movie,Episode", KeywordFilter = "Cyberpunk,Blade Runner,Matrix,Ghost in the Shell,Altered Carbon,Akira,Cyber", LogoColor = "#ec4899", RandomSeed = 131 },
        new() { Id = "ch_32", ChannelNumber = "32", Name = "Horror",                         IncludeItemTypes = "Movie,Episode", GenreFilter = "Horror", LogoColor = "#991b1b", RandomSeed = 132 },
        new() { Id = "ch_33", ChannelNumber = "33", Name = "Saturday AM cartoons",           IncludeItemTypes = "Episode",       GenreFilter = "Animation", MaxYear = 2005, LogoColor = "#f97316", RandomSeed = 133 },
        new() { Id = "ch_34", ChannelNumber = "34", Name = "Nick/Cartoon Network",           IncludeItemTypes = "Episode",       KeywordFilter = "SpongeBob,Avatar,Adventure Time,Regular Show,Dexter,Powerpuff,Samurai Jack,Hey Arnold,Rugrats,Nickelodeon,Cartoon Network", LogoColor = "#fb923c", RandomSeed = 134 },
        new() { Id = "ch_35", ChannelNumber = "35", Name = "Multiverse/Time",                IncludeItemTypes = "Movie,Episode", KeywordFilter = "Time Travel,Multiverse,Back to the Future,Doctor Who,Quantum,Looper,Edge of Tomorrow,Groundhog,Dark", LogoColor = "#6366f1", RandomSeed = 135 },
        new() { Id = "ch_36", ChannelNumber = "36", Name = "Childhood TV",                   IncludeItemTypes = "Episode",       GenreFilter = "Family,Kids,Animation", MaxYear = 2009, LogoColor = "#14b8a6", RandomSeed = 136 },
        new() { Id = "ch_37", ChannelNumber = "37", Name = "Halloween",                      IncludeItemTypes = "Movie,Episode", KeywordFilter = "Halloween,Spooky,Treehouse of Horror,Ghost,Haunted,Pumpkin", LogoColor = "#ea580c", RandomSeed = 137 },
        new() { Id = "ch_38", ChannelNumber = "38", Name = "Xmas",                           IncludeItemTypes = "Movie,Episode", KeywordFilter = "Christmas,Xmas,Santa,Holiday,Snowman,Grinch,Elf", LogoColor = "#15803d", RandomSeed = 138 },
        new() { Id = "ch_40", ChannelNumber = "40", Name = "Prime TV",                       IncludeItemTypes = "Episode",       LogoColor = "#2563eb", RandomSeed = 140 },
        new() { Id = "ch_41", ChannelNumber = "41", Name = "Recently Added TV",              IncludeItemTypes = "Episode",       SortOrder = "DateCreatedDesc", ShuffleDeterministic = false, LogoColor = "#0284c7", RandomSeed = 141 },
        new() { Id = "ch_42", ChannelNumber = "42", Name = "Recently Added Movies",          IncludeItemTypes = "Movie",         SortOrder = "DateCreatedDesc", ShuffleDeterministic = false, LogoColor = "#0369a1", RandomSeed = 142 },
        new() { Id = "ch_43", ChannelNumber = "43", Name = "TV Drama Mix",                   IncludeItemTypes = "Episode",       GenreFilter = "Drama", LogoColor = "#334155", RandomSeed = 143 },
        new() { Id = "ch_44", ChannelNumber = "44", Name = "TV Action & Adventure",          IncludeItemTypes = "Episode",       GenreFilter = "Action,Adventure,Action & Adventure", LogoColor = "#dc2626", RandomSeed = 144 },
        new() { Id = "ch_45", ChannelNumber = "45", Name = "TV Animation Mix",               IncludeItemTypes = "Episode",       GenreFilter = "Animation", LogoColor = "#7c3aed", RandomSeed = 145 },
        new() { Id = "ch_46", ChannelNumber = "46", Name = "TV Crime Stories",               IncludeItemTypes = "Episode",       GenreFilter = "Crime", LogoColor = "#1e293b", RandomSeed = 146 },
        new() { Id = "ch_47", ChannelNumber = "47", Name = "Universal Basic Guys",           IncludeItemTypes = "Episode",       KeywordFilter = "Universal Basic Guys", LogoColor = "#4f46e5", RandomSeed = 147 },
        new() { Id = "ch_48", ChannelNumber = "48", Name = "2010s Movies",                   IncludeItemTypes = "Movie",         MinYear = 2010, MaxYear = 2019, LogoColor = "#0ea5e9", RandomSeed = 148 },
        new() { Id = "ch_49", ChannelNumber = "49", Name = "Sitcoms",                        IncludeItemTypes = "Episode",       GenreFilter = "Comedy", LogoColor = "#f59e0b", RandomSeed = 149 },
        new() { Id = "ch_50", ChannelNumber = "50", Name = "Epic Blockbusters",              IncludeItemTypes = "Movie",         GenreFilter = "Action,Adventure,Sci-Fi,Science Fiction", LogoColor = "#b45309", RandomSeed = 150 },
        new() { Id = "ch_51", ChannelNumber = "51", Name = "Monsters",                       IncludeItemTypes = "Movie,Episode", KeywordFilter = "Monster,Godzilla,King Kong,Kaiju,Frankenstein,Dracula,Werewolf,Mummy,Creature", LogoColor = "#65a30d", RandomSeed = 151 },
        new() { Id = "ch_52", ChannelNumber = "52", Name = "Holiday Animation",              IncludeItemTypes = "Movie,Episode", GenreFilter = "Animation", KeywordFilter = "Christmas,Holiday,Santa,Halloween,Thanksgiving,Easter", LogoColor = "#dc2626", RandomSeed = 152 },
        new() { Id = "ch_53", ChannelNumber = "53", Name = "Episode 1",                      IncludeItemTypes = "Episode",       EpisodeNumberFilter = 1, LogoColor = "#8b5cf6", RandomSeed = 153 },
        new() { Id = "ch_54", ChannelNumber = "54", Name = "Bottle Episodes",                IncludeItemTypes = "Episode",       KeywordFilter = "Bottle", LogoColor = "#0f766e", RandomSeed = 154 },
        new() { Id = "ch_55", ChannelNumber = "55", Name = "Mockumentary",                   IncludeItemTypes = "Episode,Movie", KeywordFilter = "The Office,Parks and Recreation,Modern Family,What We Do in the Shadows,Trailer Park Boys,Arrested Development,Spinal Tap,Best in Show,Mockumentary", LogoColor = "#64748b", RandomSeed = 155 },
        new() { Id = "ch_56", ChannelNumber = "56", Name = "Disaster",                       IncludeItemTypes = "Movie,Episode", KeywordFilter = "Disaster,Earthquake,Volcano,Tsunami,Twister,Tornado,Meteor,Armageddon,Deep Impact,2012,Day After Tomorrow", LogoColor = "#b91c1c", RandomSeed = 156 },
        new() { Id = "ch_57", ChannelNumber = "57", Name = "Best of Simpsons",               IncludeItemTypes = "Episode",       KeywordFilter = "Simpsons", LogoColor = "#eab308", RandomSeed = 157 },
        new() { Id = "ch_58", ChannelNumber = "58", Name = "Best of Family Guy",             IncludeItemTypes = "Episode",       KeywordFilter = "Family Guy", LogoColor = "#16a34a", RandomSeed = 158 },
        new() { Id = "ch_59", ChannelNumber = "59", Name = "Best of Futurama",               IncludeItemTypes = "Episode",       KeywordFilter = "Futurama", LogoColor = "#0d9488", RandomSeed = 159 },
        new() { Id = "ch_60", ChannelNumber = "60", Name = "Best of South Park",             IncludeItemTypes = "Episode",       KeywordFilter = "South Park", LogoColor = "#dc2626", RandomSeed = 160 },
        new() { Id = "ch_61", ChannelNumber = "61", Name = "Best of The Office",             IncludeItemTypes = "Episode",       KeywordFilter = "The Office", LogoColor = "#475569", RandomSeed = 161 },
        new() { Id = "ch_62", ChannelNumber = "62", Name = "Virus",                          IncludeItemTypes = "Movie,Episode", KeywordFilter = "Virus,Outbreak,Contagion,Pandemic,Epidemic,Plague,Infection,Zombie,Resident Evil,12 Monkeys", LogoColor = "#16a34a", RandomSeed = 162 },
        new() { Id = "ch_63", ChannelNumber = "63", Name = "Party TV",                       IncludeItemTypes = "Movie,Episode", GenreFilter = "Comedy,Music", LogoColor = "#db2777", RandomSeed = 163 }
    };
}
