using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace Knack.Tools;

/// <summary>
/// Emoji and symbols from the palette: ":fire" pastes 🔥, "sym deg" pastes °, straight into whatever the user was
/// typing in. Ctrl+Enter only copies it.
/// </summary>
internal static class Emoji
{
    const int MaxResults = 40;

    /// <summary>Each line: the character(s), then words to find it by (the first word is its name).</summary>
    const string EmojiTable = """
        😀 grin smile happy face
        😂 joy laugh crying tears lol
        🤣 rofl rolling laugh floor
        😊 blush smile happy
        😍 heart eyes love
        😘 kiss blow love
        😎 cool sunglasses
        🤔 thinking hmm think
        🙄 eye roll eyeroll whatever
        😴 sleeping sleep tired zzz
        😭 sob crying cry sad
        😢 cry sad tear
        😅 sweat smile phew nervous
        😬 grimace awkward yikes
        😮 wow surprised open mouth
        😱 scream shocked fear
        😡 angry mad rage
        🤯 mind blown exploding head
        🥳 party celebrate birthday
        🥺 pleading puppy eyes please
        😇 angel innocent halo
        🙃 upside down silly
        😉 wink
        😏 smirk
        🤤 drool yum
        🤮 vomit sick gross
        🤢 nauseated sick green
        🥶 cold freezing
        🥵 hot sweating
        🤡 clown
        💀 skull dead dying lol
        👻 ghost boo
        👽 alien
        🤖 robot bot
        💩 poop
        🙈 see no evil monkey
        👍 thumbs up yes ok like good
        👎 thumbs down no dislike bad
        👌 ok perfect
        ✌️ peace victory
        🤞 fingers crossed luck hope
        👏 clap applause bravo
        🙌 raised hands hooray praise
        🙏 pray please thanks thank you
        👋 wave hi hello bye
        💪 muscle strong flex
        🤝 handshake deal agree
        👀 eyes look see watching
        🫡 salute
        🤷 shrug dunno
        🤦 facepalm
        ❤️ heart love red
        🧡 orange heart
        💛 yellow heart
        💚 green heart
        💙 blue heart
        💜 purple heart
        🖤 black heart
        💔 broken heart
        💯 hundred 100 perfect
        🔥 fire flame hot lit
        ✨ sparkles shiny magic
        ⭐ star
        🌟 glowing star
        ⚡ lightning zap bolt electric
        💥 boom collision bang
        🎉 tada party popper celebrate congrats
        🎊 confetti
        🎂 cake birthday
        🎁 gift present
        🏆 trophy win winner
        🥇 gold medal first
        🎮 game controller gaming video game
        🕹️ joystick arcade
        🎲 dice die
        🎵 music note song
        🎧 headphones music
        🎬 movie clapper film
        📺 tv television
        📷 camera photo
        💻 laptop computer
        🖥️ desktop computer pc monitor
        ⌨️ keyboard
        🖱️ mouse
        📱 phone mobile
        🔋 battery
        🔌 plug power
        💡 bulb idea light
        🔧 wrench fix tool
        🔨 hammer build
        ⚙️ gear settings cog
        🔒 lock locked secure
        🔑 key password
        📌 pin pushpin
        📎 paperclip clip attach
        📝 memo note write
        📅 calendar date
        ⏰ alarm clock time
        ⏳ hourglass wait loading
        📦 package box parcel delivery
        📈 chart up increase growth
        📉 chart down decrease
        💰 money bag rich
        💸 money flying spend
        💵 dollar cash bill
        🛒 cart shopping
        🚀 rocket launch ship
        ✈️ plane airplane flight travel
        🚗 car drive
        🏠 house home
        🌍 earth globe world
        ☀️ sun sunny
        🌙 moon night
        🌧️ rain rainy
        ❄️ snow snowflake cold winter
        🌈 rainbow
        🌊 wave water ocean sea
        🌸 blossom flower cherry
        🌹 rose flower
        🌲 tree evergreen
        🍀 clover luck lucky
        🍕 pizza
        🍔 burger hamburger
        🍟 fries chips
        🌮 taco
        🍣 sushi
        🍜 noodles ramen
        🍿 popcorn movie
        🍩 donut doughnut
        🍪 cookie
        🍫 chocolate
        🍎 apple
        🍌 banana
        🍉 watermelon
        🍓 strawberry
        🥑 avocado
        🌶️ pepper chilli chili spicy
        ☕ coffee tea hot drink
        🍺 beer
        🍻 cheers beers
        🍷 wine
        🍸 cocktail
        🥤 drink soda cup
        🐶 dog puppy
        🐱 cat kitten
        🦊 fox
        🐻 bear
        🐼 panda
        🐸 frog
        🐵 monkey
        🦁 lion
        🐯 tiger
        🐮 cow
        🐷 pig
        🐔 chicken
        🐧 penguin
        🐢 turtle
        🐍 snake
        🐉 dragon
        🦄 unicorn
        🐝 bee
        🦋 butterfly
        🐙 octopus
        🦈 shark
        🐟 fish
        ⚽ soccer football ball
        🏀 basketball
        🏈 american football
        ⚾ baseball
        🎾 tennis
        🏒 hockey
        ⛳ golf
        🎯 target bullseye dart direct hit
        ✅ check done yes tick
        ☑️ checkbox ballot
        ❌ cross no wrong x
        ❓ question
        ❗ exclamation important
        ⚠️ warning caution
        🚫 no prohibited forbidden
        ⛔ no entry stop
        🛑 stop sign
        🆗 ok button
        🆕 new
        🔴 red circle
        🟢 green circle
        🟡 yellow circle
        🔵 blue circle
        ⬆️ up arrow
        ⬇️ down arrow
        ➡️ right arrow
        ⬅️ left arrow
        🔄 refresh repeat arrows
        ➕ plus add
        ➖ minus
        ✖️ multiply times
        ♾️ infinity
        🏳️‍🌈 rainbow flag pride
        🏁 checkered flag finish race
        🇺🇸 us flag usa america
        🇨🇦 canada flag
        🇬🇧 uk flag britain
        """;

    /// <summary>Symbols, for "sym …" (and found by ":" too).</summary>
    const string SymbolTable = """
        ° degree degrees temperature
        ± plus minus
        × times multiply
        ÷ divide division
        ≈ approx approximately about
        ≠ not equal
        ≤ less or equal
        ≥ greater or equal
        ∞ infinity
        √ square root sqrt
        π pi
        µ micro mu
        Ω ohm omega
        Δ delta change
        ∑ sum sigma
        ² squared power two
        ³ cubed power three
        ½ half
        ¼ quarter
        ¾ three quarters
        ‰ per mille
        → right arrow
        ← left arrow
        ↑ up arrow
        ↓ down arrow
        ↔ left right arrow
        ⇒ implies double arrow
        • bullet dot
        · middle dot interpunct
        … ellipsis dots
        — em dash long
        – en dash
        © copyright
        ® registered
        ™ trademark tm
        § section
        ¶ paragraph pilcrow
        † dagger
        € euro
        £ pound sterling
        ¥ yen
        ¢ cent
        ₿ bitcoin
        ✓ check tick
        ✗ cross ballot x
        ★ star black
        ☆ star white
        ♥ heart suit
        ♪ note music
        ⌘ command cmd mac
        ⌥ option mac
        ⇧ shift
        ⏎ return enter
        ⌫ backspace delete
        « left guillemet quote
        » right guillemet quote
        “” smart quotes double curly
        ‘’ smart quotes single curly apostrophe
        ¿ inverted question
        ¡ inverted exclamation
        é e acute
        ñ n tilde
        ü u umlaut
        ¯\_(ツ)_/¯ shrug dunno
        (╯°□°)╯︵ ┻━┻ table flip tableflip rage
        ┬─┬ノ( º _ ºノ) table unflip put back
        ( ͡° ͜ʖ ͡°) lenny face
        ಠ_ಠ disapproval look
        (ง'̀-'́)ง fight
        """;

    public sealed record Entry(string Text, string Name, string Words, bool Symbol);

    static readonly Lazy<List<Entry>> All = new(() => Parse(EmojiTable, false).Concat(Parse(SymbolTable, true)).ToList());

    static IEnumerable<Entry> Parse(string table, bool symbol)
    {
        foreach (var raw in table.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            // The character(s) are everything before the first word made of plain letters or digits.
            var parts = line.Split(' ');
            int i = parts.Length - 1;
            while (i > 0 && parts[i - 1].All(c => char.IsAsciiLetterOrDigit(c)) && parts[i - 1].Length > 0) i--;
            var text = string.Join(' ', parts[..i]);
            var words = string.Join(' ', parts[i..]).ToLowerInvariant();
            yield return new Entry(text, words.Split(' ')[0], words, symbol);
        }
    }

    public static IReadOnlyList<Entry> Entries => All.Value;

    /// <summary>":fire" → ("fire", any); "sym deg" → ("deg", symbols only); otherwise null.</summary>
    public static (string Query, bool SymbolsOnly)? QueryOf(string text)
    {
        var t = text.TrimStart();
        if (t.StartsWith(':') && t.Length >= 1 && !t.StartsWith("::")) return (t[1..].Trim().ToLowerInvariant(), false);
        if (t.StartsWith("sym ", StringComparison.OrdinalIgnoreCase)) return (t[4..].Trim().ToLowerInvariant(), true);
        return null;
    }

    public static List<Entry> Find(string query, bool symbolsOnly)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pool = Entries.Where(e => !symbolsOnly || e.Symbol);
        if (words.Length == 0) return pool.Where(e => e.Symbol == symbolsOnly).Take(MaxResults).ToList();
        return pool
            .Select((e, i) => (e, i))
            .Where(x => words.All(w => x.e.Words.Split(' ').Any(t => t.StartsWith(w))))
            .OrderBy(x => x.e.Name.StartsWith(words[0]) ? 0 : 1)
            .ThenBy(x => x.e.Symbol == symbolsOnly ? 0 : 1)
            .ThenBy(x => x.i)
            .Select(x => x.e).Take(MaxResults).ToList();
    }

    public static List<Palette.Item> Items(string query, bool symbolsOnly)
    {
        var list = Find(query, symbolsOnly).Select((e, i) =>
        {
            var entry = e;
            var label = string.Join(' ', entry.Words.Split(' ').Take(entry.Symbol ? 3 : 2));
            return ItemFor(entry.Text, label, i == 0);
        }).ToList();
        if (list.Count == 0)
            list.Add(new Palette.Item($"No {(symbolsOnly ? "symbol" : "emoji")} called \"{query}\"", "Try another word: fire, heart, degree, arrow, shrug…", "", () => { }, Id: Palette.NoPin));
        return list;
    }

    /// <summary>A row that pastes this emoji or symbol (also used for pinned ones).</summary>
    public static Palette.Item ItemFor(string text, string label, bool withHint = true) =>
        new($"{text}   {label}", withHint ? "Enter pastes it where you were typing · Ctrl+Enter only copies it" : "", "",
            () => Paste(text), "emoji symbol " + label, Alt: () => Copy(text),
            Saved: new Favourite { Key = "emoji:" + text, Name = label, Kind = "emoji", Value = text });

    public static bool Copy(string text)
    {
        for (int i = 0; i < 5; i++) // another app may have the clipboard open for a moment
        {
            try { Clipboard.SetText(text); return true; }
            catch { System.Threading.Thread.Sleep(30); }
        }
        return false;
    }

    /// <summary>Copy it, then press Ctrl+V in the window that's active (the palette has handed focus back by now).</summary>
    public static async void Paste(string text)
    {
        if (!Copy(text)) return;
        await Task.Delay(80); // let the window the user was in get focus back first
        SendCtrlV();
    }

    static void SendCtrlV()
    {
        const ushort VK_CONTROL = 0x11, VK_V = 0x56;
        const uint KEYUP = 0x2;
        var inputs = new[]
        {
            Key(VK_CONTROL, 0), Key(VK_V, 0), Key(VK_V, KEYUP), Key(VK_CONTROL, KEYUP),
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    static INPUT Key(ushort vk, uint flags) => new() { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } } };

    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
}
