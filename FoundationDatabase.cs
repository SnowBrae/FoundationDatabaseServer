using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace FoundationTelnetServer
{
    internal static class ServerConfig
    {
        public const int Port = 3533;
        public const int MaxClients = 4;
        public const float Version = 1.2f;
        public const string AppName = "Foundation Database";
        public static readonly string LogPath = Path.Combine(Directory.GetCurrentDirectory(), "log.txt");
        public static readonly object LogLock = new object();
        public static readonly object ActiveCountLock = new object();
        public static volatile bool EnableLogging = true;
        public static volatile bool ServerRunning = true;
        public static int ActiveClients = 0;
    }

    internal static class Logger
    {
        public static void WriteRaw(string message)
        {
            lock (ServerConfig.LogLock)
            {
                File.AppendAllText(ServerConfig.LogPath, message, Encoding.UTF8);
            }
        }

        public static void WriteLine(string message)
        {
            WriteRaw(message + Environment.NewLine);
        }

        public static void LogCommand(string? user, string command)
        {
            if (ServerConfig.EnableLogging)
            {
                string actor = string.IsNullOrWhiteSpace(user) ? "UNKNOWN" : user;
                WriteLine($"{DateTime.Now} {actor} Issued Command: '{command}'");
            }
        }
    }

    internal sealed class AnsiTerminal
    {
        private readonly NetworkStream _stream;
        private readonly StreamReader _reader;
        private readonly object _writeLock = new object();

        public AnsiTerminal(TcpClient client)
        {
            _stream = client.GetStream();
            _reader = new StreamReader(_stream, new UTF8Encoding(false), leaveOpen: true);
        }

        public void Write(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            byte[] data = Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            lock (_writeLock)
            {
                _stream.Write(data, 0, data.Length);
                _stream.Flush();
            }
        }

        public void WriteLine(string text = "")
        {
            Write(text + "\n");
        }

        public void Clear()
        {
            Write("\x1b[2J\x1b[H");
        }

        public void SetColor(ConsoleColor color)
        {
            string code = color switch
            {
                ConsoleColor.Black => "\x1b[30m",
                ConsoleColor.DarkBlue or ConsoleColor.Blue => "\x1b[34m",
                ConsoleColor.DarkGreen or ConsoleColor.Green => "\x1b[32m",
                ConsoleColor.DarkCyan or ConsoleColor.Cyan => "\x1b[36m",
                ConsoleColor.DarkRed or ConsoleColor.Red => "\x1b[31m",
                ConsoleColor.DarkMagenta or ConsoleColor.Magenta => "\x1b[35m",
                ConsoleColor.DarkYellow or ConsoleColor.Yellow => "\x1b[33m",
                ConsoleColor.Gray => "\x1b[37m",
                ConsoleColor.DarkGray => "\x1b[90m",
                ConsoleColor.White => "\x1b[97m",
                _ => "\x1b[0m"
            };
            Write(code);
        }

        public void ResetColor()
        {
            Write("\x1b[0m");
        }

        public string? ReadLine()
        {
            // Read raw bytes so Telnet IAC sequences (255 = 0xFF) don't pollute commands
            var lineBuffer = new List<byte>();
            var singleByte = new byte[1];

            while (true)
            {
                int read = _stream.Read(singleByte, 0, 1);
                if (read <= 0)
                {
                    return lineBuffer.Count > 0 ? Encoding.UTF8.GetString(lineBuffer.ToArray()) : null;
                }

                byte b = singleByte[0];

                // Telnet IAC (Interpret As Command)
                if (b == 255)
                {
                    int cmdByte = _stream.ReadByte();
                    if (cmdByte < 0) return null;

                    // WILL (251), WONT (252), DO (253), DONT (254) have a 1-byte option
                    if (cmdByte >= 251 && cmdByte <= 254)
                    {
                        _stream.ReadByte();
                    }
                    // SB (250) subnegotiation ends with IAC SE (255, 240)
                    else if (cmdByte == 250)
                    {
                        while (true)
                        {
                            int sub = _stream.ReadByte();
                            if (sub < 0) return null;
                            if (sub == 255 && _stream.ReadByte() == 240) break;
                        }
                    }
                    continue;
                }

                if (b == (byte)'\n')
                {
                    break;
                }

                if (b != (byte)'\r' && b != 0)
                {
                    // Handle backspace (0x08 or 0x7F)
                    if (b == 0x08 || b == 0x7F)
                    {
                        if (lineBuffer.Count > 0)
                        {
                            lineBuffer.RemoveAt(lineBuffer.Count - 1);
                        }
                    }
                    else
                    {
                        lineBuffer.Add(b);
                    }
                }
            }

            return Encoding.UTF8.GetString(lineBuffer.ToArray());
        }
    }

    internal sealed class ClientSession
    {
        public string? CurrentUser { get; set; }
        public string Prompt => $"{(CurrentUser ?? "guest").ToLower()}@Cadre-4:";
    }

    internal sealed class DatabaseEngine
    {
        private readonly AnsiTerminal _io;
        private readonly ClientSession _session;
        private readonly TcpListener _listener;

        public DatabaseEngine(AnsiTerminal io, ClientSession session, TcpListener listener)
        {
            _io = io;
            _session = session;
            _listener = listener;
        }

        public void Run()
        {
            _io.ResetColor();
            _io.WriteLine($"=== {ServerConfig.AppName} V{ServerConfig.Version} (Telnet) ===");
            PseudoLogIn();

            while (ServerConfig.ServerRunning)
            {
                _io.SetColor(ConsoleColor.White);
                _io.Write(_session.Prompt);
                string? rawCmd = _io.ReadLine();
                if (rawCmd == null) break;

                Logger.LogCommand(_session.CurrentUser, rawCmd);
                string cmd = rawCmd.ToUpper();

                if (cmd == "")
                {
                    // Do nothing since nothing was entered.
                }
                else if (cmd == "HELP")
                {
                    DisplayHelp();
                }
                else if (cmd == "LEGEND")
                {
                    DisplayLegend();
                }
                else if (cmd == "LS" || cmd == "DIR")
                {
                    _io.SetColor(ConsoleColor.Green);
                    _io.WriteLine("<FOLDER> Corporate Personnel");
                    _io.WriteLine("<FOLDER> Foundation Personnel");
                    _io.WriteLine("<FOLDER> Gorgons");
                    if (_session.CurrentUser == "HANDLERSNOWVEIL")
                    {
                        _io.WriteLine("<FOLDER> Harpies");
                        _io.WriteLine("<FOLDER> Rebel Personnel");
                    }
                    _io.WriteLine("<FOLDER> Locations");
                    _io.WriteLine("<FOLDER> Mission Logs");
                }
                else if (cmd == "CD CORPORATE PERSONNEL")
                {
                    if (!HandleCorporatePersonnel()) break;
                }
                else if (cmd == "CD FOUNDATION PERSONNEL")
                {
                    if (!HandleFoundationPersonnel()) break;
                }
                else if (cmd == "CD REBEL PERSONNEL")
                {
                    if (!HandleRebelPersonnel()) break;
                }
                else if (cmd == "CD GORGONS")
                {
                    if (!HandleGorgons()) break;
                }
                else if (cmd == "CD HARPIES")
                {
                    if (!HandleHarpies()) break;
                }
                else if (cmd == "CD LOCATIONS")
                {
                    if (!HandleLocations()) break;
                }
                else if (cmd == "CD MISSION LOGS")
                {
                    if (!HandleMissionLogs()) break;
                }
                else if (HandleSharedCommands(cmd))
                {
                    // Handled
                }
            }
        }

        private bool HandleSharedCommands(string cmd)
        {
            if (cmd == "BUNNY")
            {
                WatershipDown();
                return true;
            }
            if (cmd == "ENABLE_LOGGING")
            {
                if (_session.CurrentUser == "HANDLERSNOWVEIL")
                {
                    Logger.WriteLine($"{DateTime.Now} Enabling logging. Hello!");
                    ServerConfig.EnableLogging = true;
                }
                else
                {
                    _io.SetColor(ConsoleColor.Red);
                    _io.WriteLine("Error, access denied.");
                }
                return true;
            }
            if (cmd == "DISABLE_LOGGING")
            {
                if (_session.CurrentUser == "HANDLERSNOWVEIL")
                {
                    Logger.WriteLine($"{DateTime.Now} Disabling logging. Goodbye!");
                    ServerConfig.EnableLogging = false;
                }
                else
                {
                    _io.SetColor(ConsoleColor.Red);
                    _io.WriteLine("Error, access denied.");
                }
                return true;
            }
            if (cmd == "LOGGING_STATUS")
            {
                if (_session.CurrentUser == "HANDLERSNOWVEIL")
                {
                    _io.WriteLine(ServerConfig.EnableLogging
                        ? "Logging is currently ENABLED."
                        : "Logging is currently DISABLED.");
                }
                else
                {
                    _io.SetColor(ConsoleColor.Red);
                    _io.WriteLine("Error, access denied.");
                }
                return true;
            }
            if (cmd == "EXIT")
            {
                _io.WriteLine("Disconnecting session...");
                return false;
            }
            if (cmd == "SHUTDOWN")
            {
                if (_session.CurrentUser == "HANDLERSNOWVEIL")
                {
                    Logger.WriteLine($"{DateTime.Now} { _session.CurrentUser } Issued Command: 'SHUTDOWN'");
                    _io.WriteLine("Shutting down Foundation Database server...");
                    ServerConfig.ServerRunning = false;
                    _listener.Stop();
                }
                else
                {
                    _io.SetColor(ConsoleColor.Red);
                    _io.WriteLine("Error, access denied.");
                }
                return true;
            }
            if (cmd == "PWD")
            {
                _io.SetColor(ConsoleColor.Blue);
                _io.WriteLine("\\cadre4\\remote\\database\\");
                return true;
            }
            if (cmd == "CLEAR")
            {
                _io.Clear();
                return true;
            }
            return false;
        }

        private string? PromptAndLogSubCommand()
        {
            _io.SetColor(ConsoleColor.White);
            _io.Write(_session.Prompt);
            string? raw = _io.ReadLine();
            if (raw == null) return null;
            Logger.LogCommand(_session.CurrentUser, raw);
            return raw.ToUpper();
        }

        private void PseudoLogIn()
        {
            while (_session.CurrentUser == null && ServerConfig.ServerRunning)
            {
                _io.Clear();
                _io.WriteLine("Select User:");
                _io.WriteLine("1. Handler Snowveil");
                _io.WriteLine("2. Junko");
                _io.WriteLine("3. Kuro");
                _io.WriteLine("4. Nova");
                string? userName = _io.ReadLine();
                if (userName == null) return;

                _io.Clear();
                _io.WriteLine("Input password:");
                string? passWord = _io.ReadLine();
                if (passWord == null) return;

                if ((userName == "Handler Snowveil" && passWord == "REDACTED") ||
                    (userName == "1" && passWord == "REDACTED"))
                {
                    _session.CurrentUser = "HANDLERSNOWVEIL";
                    if (ServerConfig.EnableLogging)
                    {
                        Logger.WriteRaw($" Logged in as: {_session.CurrentUser}\n");
                    }
                    _io.Clear();
                    _io.SetColor(ConsoleColor.Cyan);
                    _io.WriteLine("Welcome, Handler Snowveil.");
                    _io.SetColor(ConsoleColor.White);
                }
                else if ((userName.ToLower() == "junko" && passWord == "74288539") ||
                         (userName == "2" && passWord == "74288539"))
                {
                    _session.CurrentUser = "JUNKO";
                    if (ServerConfig.EnableLogging)
                    {
                        Logger.WriteRaw($" Logged in as: {_session.CurrentUser}\n");
                    }
                    _io.Clear();
                    _io.WriteLine("Welcome, Junko Schwarz.");
                }
                else if ((userName.ToLower() == "kuro" && passWord == "35400225") ||
                         (userName == "3" && passWord == "35400225"))
                {
                    _session.CurrentUser = "KURO";
                    if (ServerConfig.EnableLogging)
                    {
                        Logger.WriteRaw($" Logged in as: {_session.CurrentUser}\n");
                    }
                    _io.Clear();
                    _io.WriteLine("Welcome, Kuro.");
                }
                else if ((userName.ToLower() == "nova" && passWord == "82469137") ||
                         (userName == "4" && passWord == "82469137"))
                {
                    _session.CurrentUser = "NOVA";
                    if (ServerConfig.EnableLogging)
                    {
                        Logger.WriteRaw($" Logged in as: {_session.CurrentUser}\n");
                    }
                    _io.Clear();
                    _io.WriteLine("Welcome, NOVA.");
                }
            }
        }

        private bool HandleCorporatePersonnel()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    _io.WriteLine("<FILE> Mr. Edward Schwarz");
                    if (_session.CurrentUser != "KURO")
                    {
                        _io.WriteLine("<FILE> Mx. Alex Doran");
                    }
                }
                else if (cmd2 == "HELP") DisplayHelp();
                else if (cmd2 == "LEGEND") DisplayLegend();
                else if (cmd2 == "READ MR. EDWARD SCHWARZ" || cmd2 == "READ EDWARD SCHWARZ")
                {
                    CorporateAssetReadOut(
                        corporationName: "WhiteWood, Inc.",
                        employeeName: "Edward Schwarz",
                        employeeRoles: "CFO",
                        assetRoles: "Primary Investor | Project Eclipse",
                        employeeInfo: "A tall, large man with a heavily genetically engineered body.\nObscenely muscular with matching physical strength.",
                        employeePersonality: "A violent, abusive man. His mind has been corroded by the volume of his wealth\nand he does not believe he will ever face consequences for his actions, or lack thereof.\nDoes not always respect the Foundation's orders and may choose to ignore a summons from time to time.\nThis will prove a problem for him, if it is not addressed in a timely manner.",
                        assetInfo: "The Foundation's primary interest in Mr. Schwarz is due to the amount of\ncapital he is able to provide, both personally and through his position as\nCFO of WhiteWood, Inc.",
                        employeeDynamics: "Mr. Schwarz has an abusive relationship with his \"daughter\" Junko.\nHe views her simultaneously as his daughter and as his property.\nHe frequently will make requests to have her off-base and away from Foundation security personnel,\nclaiming his own security is \"just as good\"."
                    );
                }
                else if (cmd2 == "READ MX. ALEX DORAN" || cmd2 == "READ ALEX DORAN")
                {
                    CorporateAssetReadOut(
                        corporationName: "The Terminal Group",
                        employeeName: "Alex Doran",
                        employeeRoles: "Senior Investment Manager",
                        assetRoles: "Key Benefactor | Project Erysichthon",
                        employeeInfo: "Mx. Doran is tall, lithe, and conventionally attractive.\nThey are most often seen wearing monochromatic suits or dresses, in contrast to their vibrantly dyed hair.",
                        employeePersonality: "Mx. Doran is incredibly soft spoken, but their voice can certainly carry weight and authority when necessary. ",
                        assetInfo: "The Foundation holds interest in Mx. Doran due to their position within the Terminal Group.\nAs a SIM, they are able to make key investment decisions without review, and as such\nhaving them as an asset gives the Foundation access to a large amount of capital.",
                        employeeDynamics: "Mx. Doran has a form of relationship with 431-ERYSICHTHON which is marked by\na possessive, aristocratic curiosity that contrasts sharply with Dr. Colton's more paternal relationship.\nDoran often insists on \"private reviews\" of Erys' progress, ranging from purely clinical readings to\nexplicit sexual encounters, bordering on sexual abuse. They bear no regard for\nErys' opinion on the matter, instead using their own judgement and satisfaction as the guiding\nfactor for when they end their reviews. This has resulted in occasional damage to 431, which they have had to pay to repair."
                    );
                }
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\CorporatePersonnel\\");
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleFoundationPersonnel()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Green);
                    _io.WriteLine("<FOLDER> Staff");
                    _io.WriteLine("<FOLDER> Pilots");
                }
                else if (cmd2 == "HELP") DisplayHelp();
                else if (cmd2 == "LEGEND") DisplayLegend();
                else if (cmd2 == "CD STAFF")
                {
                    if (!HandleStaff()) return false;
                }
                else if (cmd2 == "CD PILOTS")
                {
                    if (!HandlePilots()) return false;
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\FoundationPersonnel\\");
                }
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleStaff()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    if (_session.CurrentUser != "KURO")
                    {
                        _io.WriteLine("<FILE> Dr. Aoi Usagi");
                    }
                    _io.WriteLine("<FILE> Dr. James Colton");
                    _io.WriteLine("<FILE> Handler Snowveil");
                    if (_session.CurrentUser == "HANDLERSNOWVEIL")
                    {
                        _io.WriteLine("<FILE> Lambda Division");
                    }
                    _io.WriteLine("<FILE> Lilyanna Flynn");
                    _io.WriteLine("<FILE> Linus Murphy");
                    _io.WriteLine("<FILE> Dr. Lucy Kartause");
                    _io.WriteLine("<FILE> Lotus Prohaska");
                    _io.WriteLine("<FILE> Sciel Kaplan");
                }
                else if (cmd2 == "READ DR. AOI USAGI" || cmd2 == "READ AOI USAGI")
                {
                    FoundationAssetReadOut(
                        assetName: "Dr. Aoi Usagi",
                        assetRoles: "Psychotherapist | Project BlueRabbit",
                        assetAppearance: "Dr. Usagi has the appearance of an older woman, roughly in her fifties.\nShe has dyed blue hair, fading to white at the roots.\nShe has grey eyes with bags underneath them.\nShe wears glasses, and has multiple piercings in her ears.\nShe has a prosthetic left arm and hand, attaching at the elbow.",
                        assetPersonality: "The original Aoi Usagi was a rebellion leader, in charge of IOTA-27 until her death in 3555.\nA foundation operative embedded at the base was able to retrieve a sufficient DNA sample from the body for us to begin Project BlueRabbit,\na project intended to re-create Aoi Usagi to re-purpose her image into one for The Foundation.\nReports state she was strong-willed, stubborn, and courageous.\n\nThe new Aoi Usagi is a Vatgrown human, maintaining the appearance of the original.\nShe is calm, gentle, and nurturing, wanting nothing more than to undo all the harm she believes she caused with her part in the rebellion.\nShe has been trained in psychology and physiotherapy, and serves as a therapist on-site at CHARLIE-15 for both staff and Girls alike.",
                        assetInfo: "Aoi is motivated by a desire to undo the harm caused by her progenitor.\nShe wants to bring an end to the fighting, and wants to help people reconcile with themselves over what they may have been forced to do to bring about peace.",
                        assetDynamics: "Dr. Usagi has been Junko's primary educator, teaching her to speak, read, write, and develop into a functional Girl.\n\nAt present, Dr. Usagi is being kept away from Kuro until we can determine the risk to Kuro's re-education regimen.\nDr. Usagi has expressed a desire to see Kuro, but understands the inherent risks and has not tried to press the matter."
                    );
                }
                else if (cmd2 == "READ DR. JAMES COLTON" || cmd2 == "READ JAMES COLTON")
                {
                    FoundationAssetReadOut(
                        assetName: "Dr. James Colton",
                        assetRoles: "Chief Bio-Engineer | Project Erysichthon",
                        assetAppearance: "Dr. Colton is a man in his mid-forties, with brown hair and soft brown eyes.\nHe has pierced ears and wears thick, plastic-rimmed glasses.\nHe wears his lab coat everywhere, not just in his lab.",
                        assetPersonality: "Dr. Colton is a man who's personality can shift, dependent on who he is interacting with.\nWhen interacting with his Foundation oversight committee, he is professional, calm, and collected, making a point to remain respectful\nand polite. When interacting with one of his projects, he takes on a more paternal, nurturing role, often\nblurring the line between researcher and father figure to them.",
                        assetInfo: "Dr. Colton values his legacy greatly, and takes pride in his work as Chief bio-engineer over Project Erysichthon.",
                        assetDynamics: ""
                    );
                }
                else if (cmd2 == "READ HANDLER SNOWVEIL")
                {
                    FoundationAssetReadOut(
                        assetName: "Handler Amalthea Snowveil",
                        assetRoles: "Senior Officer | Handler | Girlframe Program | Cadre 4",
                        assetAppearance: "Miss Snowveil is a shorter woman in her mid-thirties with black hair and striking green eyes.\nHer complexion is pale, with a smattering of light freckles across Her cheeks and nose.\nShe is always seen wearing Her customized Foundation uniform: A dark black leather longcoat adorned with snowflake patterning along the bottom hem.\nOn Her head She wears a matching military cap, and on Her hands She wears black leather gloves.",
                        assetPersonality: "Miss Snowveil is, contrary to Her position, surprisingly gentle and nurturing towards Her subordinates.\nShe is one of the few people to view pilots as people, even if legally they're not human.\nShe pays attention to Her pilots, remembering things such as birthdays, psychological pressure-points, and even individual achievements of those under her command.\n\nHandler Snowveil has an almost zero-tolerance policy for outside interference with Her unit.\nWhen upper-level \"suits\" attempt to excessively harm Her pilots, She positions Herself as their shield.\nHer authority is law in Quadrant 12, and She has had multiple people\n'disappeared' for daring to cause irreparable damage to any of Her girls.",
                        assetInfo: "She is motivated by the furthering of her legacy and the survival of her charges. She is driven not by systemic control,\nbut by ensuring her operatives survive and thrive, defining her success by the resilience she instills in them.",
                        assetDynamics: "Handler Snowveil has a strong bond with all of Her pilots.\nWith Junko, She is firm, guiding, and professional. She recognizes the form of care that Junko needs to be able to thrive, and gives it.\nWith Kuro, She is firm, corrective, and expectant of great things. She knows what Kuro is capable of, and wishes to guide it towards its true strength.\nWith Nova, She is calm, gentle, and patient, understanding that the Girl needs a little extra care when being interacted with."
                    );
                }
                else if (cmd2 == "READ LAMBDA DIVISION")
                {
                    FoundationAssetReadOut(
                        assetName: "Lambda Division",
                        assetRoles: "Elite Security Force | Personal Military",
                        assetAppearance: "Members of Lambda Division wear heavier armor than standard security forces, and carry bigger guns.\nMembers of Lambda Division wear a form of powered armor, capable of utilizing special light refraction technology to cloak the wearer.",
                        assetPersonality: "Lambda Division are the elite security force in Quadrant 12, answering directly and only to Handler Snowveil.\nWhen operating outside of Her direct presence, Lambda Division carries her full authority.",
                        assetInfo: "Members of Lambda Division are chosen specifically for their loyalty to Handler Snowveil, each member is personally assigned by Her.\nEach member of Lambda Division is granted the highest level of security clearance, granting them access to the entirety of whichever site\nthey are deployed to, with the exception of Handler-designated special-access-zones. Usually, though, such zones will have a special deployment of Lambda Division soldiers anyway.",
                        assetDynamics: "N/A"
                    );
                }
                else if (cmd2 == "READ LILYANNA FLYNN")
                {
                    string info, roles, dynamics;
                    if (_session.CurrentUser != "HANDLERSNOWVEIL")
                    {
                        info = "[CLASSIFIED-IOTA]";
                        roles = "[CLASSIFIED-IOTA]";
                        dynamics = "[CLASSIFIED-IOTA]";
                    }
                    else
                    {
                        info = "Lilyana is currently deployed under deep cover as Nataliya Petrovna. Her original mission was to report on rebel movements, specifically those of Aoi Usagi and her family.\nAfter Aoi's death, Lilyana was the one who retrieved a DNA sample so that she could be remade.\nAfter Aoi's death, Lilyana continued her mission of monitoring Aoi's family, focusing her attention on Kuro Usagi instead.\nHer current mission is to misdirect rebels while simultaneously relaying movements to us to ensure we can remain prepared.";
                        roles = "Deep Cover Spy";
                        dynamics = "Lilyana was the radio operator for many missions which Kuro went on when she was a rebel. The two were sporadic lovers alongside having a strong friendship.";
                    }

                    FoundationAssetReadOut(
                        assetName: "Lilyanna Flynn",
                        assetRoles: roles,
                        assetAppearance: "Lilyanna is a short, lithe, and mousy woman. She has blonde hair that is often tied back in a ponytail, brown eyes, and ears with multiple piercings in each.",
                        assetPersonality: "Lilyana is bubbly, outgoing, and friendly. Often described as \"a natural charmer\" by those who interact with her.\nShe is quite skilled at bridging different personalities and bringing potential opponents into a mutual respect for each other.",
                        assetInfo: info,
                        assetDynamics: dynamics
                    );
                }
                else if (cmd2 == "READ LINUS MURPHY")
                {
                    FoundationAssetReadOut(
                        assetName: "Linus Murphy",
                        assetRoles: "Base Security | Mockingbird Division",
                        assetAppearance: "As a security guard, Linus is most often scene in uniform: A blue button up shirt, a blue plate carrier, and a black foundation cap. He has brown hair and striking purple eyes.",
                        assetPersonality: "Linus is quite laid-back and largely unconcerned with most things. He takes his job seriously, but lacks ambition.",
                        assetInfo: "Linus is mute, and communicates primarily via Foundation Standard Sign Language (FSSL).",
                        assetDynamics: "Linus has taken to Nova somewhat, the two bonding silently over drawn pictures and scrawled messages. The two share a close bond, which the Foundation believes is contributing to Nova's recovery."
                    );
                }
                else if (cmd2 == "READ DR. LUCY KARTAUSE" || cmd2 == "READ LUCY KARTAUSE")
                {
                    FoundationAssetReadOut(
                        assetName: "",
                        assetRoles: "Assistant Chief Bio-engineer | Project Eclipse",
                        assetAppearance: "Dr. Kartause is a tall, slender woman with blonde hair that she keeps tied up in a ponytail. She is often seen wearing her white coat and stethoscope, even outside her lab.",
                        assetPersonality: "Dr. Kartause is quite apathetic and invasive towards most people, including her patients. She does not care for her experiments as anything more than that,\nand does not view them as technically sapient.",
                        assetInfo: "She is only motivated by one thing: results. She does not care how she gets them, she does not care who might get hurt,\nshe does not care about anything but getting the results that she knows her research will bring.",
                        assetDynamics: "Kartause is a woman with little empathy for JUNKO. She sees JUNKO for the object it legally is, and a petri dish experiment for what it means for her scientific career."
                    );
                }
                else if (cmd2 == "READ LOTUS PROHASKA")
                {
                    FoundationAssetReadOut(
                        assetName: "Lotus Prohaska",
                        assetRoles: "Frame Mechanic | Girlframe Program",
                        assetAppearance: "Lotus is a woman thirty years of age, and stands at just shy of six feet tall. Her hair is dyed black, has soft waves, and sits at neck length on her head.\nShe is always seen wearing silver framed round glasses, the lenses tinted a dark blue to hide the damaged iris in her right eye.",
                        assetPersonality: "She is a dedicated worker, often spending her time working on various machines and Frames. While Lotus is a rather happy-go-lucky kind of person, she isn't often one to initiate conversation the first time she meets someone. ",
                        assetInfo: "N/A",
                        assetDynamics: "N/A"
                    );
                }
                else if (cmd2 == "READ SCIEL KAPLAN")
                {
                    string info = _session.CurrentUser == "HANDLERSNOWVEIL"
                        ? "As a member of Lambda Division, Kaplan reports directly to Handler Snowveil, feeding her intel from ALPHA-1 regarding any rising dissent at the site.\nShe is currently on a mission to root out the current director of the site for having ties to the Malachite Reformation and siphoning funding for them."
                        : "[CLASSIFIED LAMBDA]";

                    FoundationAssetReadOut(
                        assetName: "Sciel Kaplan",
                        assetRoles: "Surveillance Specialist | Lambda Division",
                        assetAppearance: "Sciel Kaplan is a woman in her mid thirties. She has dark hair reaching just below her shoulders, which is greying at the front.\nShe has brown eyes, and tan skin. The left side of her body is covered in burn scarring from an explosion, with a piece of shrapnel visibly embedded in her skull over her left eye.",
                        assetPersonality: "Kaplan is a very easily startled woman, often jumping at her own shadow even. She is visibly anxious at nearly all moments,\nthough behind her anxiety is an almost cold calculating mind, constantly working to analyze and examine her situation to ensure she remains on top of things.",
                        assetInfo: info,
                        assetDynamics: "N/A"
                    );
                }
                else if (cmd2 == "HELP") DisplayHelp();
                else if (cmd2 == "LEGEND") DisplayLegend();
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\FoundationPersonnel\\Staff\\");
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandlePilots()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    _io.WriteLine("<FILE> Junko");
                    _io.WriteLine("<FILE> Kuro");
                    _io.WriteLine("<FILE> Nova");
                    if (_session.CurrentUser != "KURO")
                    {
                        _io.WriteLine("<FILE> Erysichthon");
                    }
                    // _io.WriteLine("<FILE> Francesca McNally");
                }
                else if (cmd2 == "HELP") DisplayHelp();
                else if (cmd2 == "LEGEND") DisplayLegend();
                else if (cmd2 == "READ JUNKO")
                {
                    FoundationPilotReadout(
                        pilotName: "Junko Schwarz",
                        pilotFrame: "The Prince",
                        pilotAppearance: "A clone based off of Kuro. It is artificially kept short, always looking up at staff.\nIt has big brown eyes that still shine with the indoctrination of the Foundation's ideology as it's all Junko has known.\nIt has sleek red hair that falls to the small of her back, it maintains this ever since Mr. Schwarz got angry with it.\nIt has flawless skin, if you ignore the bruises on her neck and waist and hips and thighs.\nIt maintains a lithe frame, for it is never fed enough to abate the hunger it feels.",
                        pilotPersonality: "Junko is calm, cool, and professional. She bears little outward emotion, and carries out orders without question.",
                        pilotInfo: "Project Eclipse began immediately upon the retrieval of Kuro Usagi, intended to create a\nclone of her and implant her piloting skills, so as to ensure the Foundation will have a consistent supply of good pilots.\nJunko is the culmination of that project: a pilot who bears all of Kuro's skills and rage, but that remains subservient to The Foundation.",
                        pilotDynamics: "Junko has a strong rivalry with Kuro, often times taunting and jeering at the other."
                    );
                }
                else if (cmd2 == "READ KURO")
                {
                    string info = _session.CurrentUser != "HANDLERSNOWVEIL"
                        ? "Kuro is quite depressed and muted, suffering from an inner turmoil which it avoids showing to others.\nIt suffers from flashbacks and traumatic memory suppression. Special care should be taken to avoid triggering additional flashbacks."
                        : "Kuro is quite depressed and muted, suffering from an inner turmoil which it avoids showing to others.\nIt suffers from flashbacks and traumatic memory suppression. Special care should be taken to avoid triggering additional flashbacks.\nKuro Usagi is a former rebel pilot, captured and re-educated by the Foundation and Handler Snowveil.\nIt was captured as a result of a deployment of 431-Erysicthon, Handler Snowveil's elite pilot.\nKuro's memory has been largely suppressed as a result of Handler Snowveil's careful conditioning and manipulation.\nKuro must be kept away from Erys and Kat due to the risk of causing memory suppression failure.";

                    FoundationPilotReadout(
                        pilotName: "Kuro Usagi",
                        pilotFrame: "PROJECT ANKOU - Sköll",
                        pilotAppearance: "Kuro is just short of 6 foot, with shoulder length red hair that looks like flame.\nShe has a comely face, with hazel eyes and some wrinkles, even at her young age, revealing the stress she has experienced.",
                        pilotPersonality: "Kuro is a pilot with a strong sense of justice and a high volume of empathy, making her ideal to pilot Sköll.\nWith the frame equipped with the LETP, Kuro is capable of sensing other people's emotions,\ngiving it a unique type of empathy and allowing it to minimize civilian casualties.",
                        pilotInfo: info,
                        pilotDynamics: "Kuro has a rivalry with Junko, often taunting and sneering and threatening the other pilot."
                    );
                }
                else if (cmd2 == "READ FRANCESCA MCNALLY" || cmd2 == "READ FRANCESCA")
                {
                    FoundationPilotReadout(
                        pilotName: "1stLt. Francesca McNally",
                        pilotFrame: "",
                        pilotAppearance: "",
                        pilotPersonality: "",
                        pilotInfo: "Junko's combat tutor. Originally a pilot for The Foundation, she lost her cadre and used saved up permissions and privileges to buy her personhood back and became a tutor for new pilots instead.\nShe remains on Foundation payroll, and is one of the few recipients of the neural-link surgery who is recognized as a person, legally.",
                        pilotDynamics: ""
                    );
                }
                else if (cmd2 == "READ ERYSICHTHON")
                {
                    FoundationPilotReadout(
                        pilotName: "Erys",
                        pilotFrame: "CONSUME - Katavrochthistis",
                        pilotAppearance: "431-Erysichthon (Shortened \"Erys\") is a smaller girl at just below five feet tall. She has messy green hair and piercing bright green eyes.\nShe is most often seen wearing a black bodysuit with a pair of shorts and a chest harness over top of it.\nThere is often bruising around its wrists and on the backs of its hands.\nIt wears a collar and muzzle as well when not under direct supervision of Handler Snowveil.",
                        pilotPersonality: "Erys is a quiet Girl, deferring to Handler Snowveil and Dr. Colton's guidance. When outside of their immediate presence, Erys remains quiet and observant.\nErys understands its mission and its directives, and is capable of independent action when required of it.",
                        pilotInfo: "Experiment 431, Colloquially refered to as \"Erysichthon\", \"431\", or \"Erys\" is a vat-grown girl designed to pilot the CONSUME frame.\nPer EXPERIMENT LOG 431-E-ALPHA-14 and EXPERIMENT LOG 431-E-ALPHA-16, should be kept muzzled when not in its frame to minimize risk factors due to hunger bleedover from its frame.",
                        pilotDynamics: "Erys has been instructed to avoid contact with Kuro for the foreseeable future due to Erys' involvement with Kuro's capture.\nWe believe that contact will trigger a memory suppression failure in Kuro, which could potentially result in a psychotic break."
                    );
                }
                else if (cmd2 == "READ NOVA")
                {
                    FoundationPilotReadout(
                        pilotName: "Nova",
                        pilotFrame: "JANUS - BROKEN TWIN",
                        pilotAppearance: "Nova is a smaller Girl with pale skin and red eyes.\nIt often can be seen wearing a white jacket, and has a pair of chains around its wrists which were formerly restraints,\nbut due to an unknown form of void corruption have become a sort of extension of Nova's arms,\ncapable of fine-motor manipulation and surprisingly precise action.",
                        pilotPersonality: "Nova is a quiet, somewhat reserved Girl who does not speak as much as it used to.\nIt frequently struggles to maintain conversations, instead vocalising with different cries and whines,\nrather than with words.",
                        pilotInfo: "Project NOVA began when [REDACTED] returned fused to its Frame.\nFormerly a CHANGELING Type Frame, we reclassified Frame and pilot together as a JANUS Type.\nWe have been studying the mechanism through which the fusion took place,\nas it seems to mimic the technological methods used by the foundation—with void energy and\nbiomass making up the connections and power conduits, rather than copper and steel.",
                        pilotDynamics: "Nova does not, at present, have any strong dynamics with another pilot.\nIt does have a strong bond with the guard stationed in its hall, SSgt. Linus Murphy.\nFurther, reports have been made of it speaking to something when all alone in its room, prompting an investigation."
                    );
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\FoundationPersonnel\\Pilots\\");
                }
                else if (cmd2 == "CD.." || cmd2 == "CD ..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleRebelPersonnel()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    _io.WriteLine("<FILE> Lotte Gerhardt");
                    _io.WriteLine("<FILE> Nira Stinger");
                    _io.WriteLine("<FILE> Anya Rostova");
                    _io.WriteLine("<FILE> Nataliya Petrovna");
                }
                else if (cmd2 == "READ LOTTE GERHARDT")
                {
                    RebelPilotReadout(
                        pilotName: "Lotte Gerhardt",
                        pilotFrame: "DOCTORDOCTOR MK II",
                        pilotAppearance: "Lotte Gerhardt is a 6'2 woman, 26 years of age. She has sandy blonde hair and yellowish hazel eyes.\nHer left eye is missing, and she covers it with an eyepatch. She has a burn scar around her left eye.",
                        pilotPersonality: "While within the Foundation, Lotte was bright and cheerful, often seen with a broad smile on her face.\nOur operative at IOTA-27 reports that this demeanour has not meaningfully changed, though Lotte does appear to be more \"haunted[sic]\" than she used to.",
                        pilotInfo: "Lotte is a former Foundation pilot who defected as a result of severe mistreatment while under her previous handler.\nHer previous handler was the one to take her eye, burning it out with a hot iron as punishment for allegedly allowing a cadre member to become a harpy.",
                        pilotDynamics: "N/A"
                    );
                }
                else if (cmd2 == "READ NIRA STINGER")
                {
                    RebelPilotReadout(
                        pilotName: "Nira Stinger | BAKENEKOばけ猫",
                        pilotFrame: "Enforcer - 因果INGA-609",
                        pilotAppearance: "Nira Stinger is missing her right eye, a metal eyepatch covering the socket.\nHer remaining eye is red, contrasting sharply with her bright white hair.\nShe wears a large, draping duster that hides both her organic parts and a large portion of her augments.",
                        pilotPersonality: "Stinger is strong-willed and aggressively anti-Foundation, her interactions with Cadre-4 during MISSION-12-3568-04-15-CADRE4 showing such.\nShe bears strong resentment for the Foundation, and has attempted to turn any girl she interacts with against us.",
                        pilotInfo: "Stinger is a former foundation asset, a deserter who abandoned her post for reasons unknown to The Foundation.",
                        pilotDynamics: "N/A"
                    );
                }
                else if (cmd2 == "READ ANYA ROSTOVA")
                {
                    RebelAssetReadOut(
                        assetName: "Anya Rostova",
                        assetRoles: "Frame Mechanic | The Malachite Reformation",
                        assetAppearance: "Rostova is a tall, gangly, spindly woman. She stands at just over six foot, and is quite thin, with very little mass to her body.\nShe wears thick glasses and sports a black neck-length haircut. She is not known to smile.",
                        assetPersonality: "Rostova has been described as \"Enigmatic yet practical. The kind of person who's a bit abrasive, but you put up with\nbecause they're normally right about what they say. Pointed and driven, not afraid to say what's on their mind.\" by our operative at IOTA-27",
                        assetInfo: "The Foundation is interested in 957 due to her prowess and capabilities as a mechanic. Reports from Operative Flynn indicate that she does not share in the rebel's beliefs.\nRather, she is motivated by their coin and the relationships she has formed with the rebels themselves. A mission is being prepared to obtain her, scheduled for 3568-08-15",
                        assetDynamics: "The primary mechanic Kuro went to to have her mech tuned and fixed. A quiet understanding between the two, they both half-admired each other. Kuro admired her for her flexible ability to deal with whatever insane stunts she had pulled, managing to pull her mech back together from the brink more than once, and Rostova for being of the few people who saw first hand just the length Kuro was willing to go to (in her eyes) for the continued survival of the rebellion."
                    );
                }
                else if (cmd2 == "READ NATALIYA PETROVNA")
                {
                    RebelAssetReadOut(
                        assetName: "Nataliya \"Nat\" Petrovna",
                        assetRoles: "Radio Operator | The Malachite Reformation",
                        assetAppearance: "Nataliya is a short, lithe, and mousy woman. She has blonde hair that is often tied back in a ponytail, brown eyes, and ears with multiple piercings in each.",
                        assetPersonality: "Nataliya is described as bubbly, outgoing, and friendly, and often as \"a natural charmer\" by those who interact with her.\nShe is quite skilled at bridging different personalities and bringing potential opponents into a mutual respect for each other.",
                        assetInfo: "Nataliya is an operator at site IOTA-27, and as such is privy to operational data and information about movements of rebel forces.",
                        assetDynamics: "Nataliya was the radio operator for many missions which Kuro went on when she was a rebel. The two were sporadic lovers alongside having a strong friendship."
                    );
                }
                else if (cmd2 == "HELP") DisplayHelp();
                else if (cmd2 == "LEGEND") DisplayLegend();
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\RebelPersonnel\\");
                }
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleGorgons()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    if (_session.CurrentUser == "HANDLERSNOWVEIL")
                    {
                        _io.WriteLine("<FILE> Ametrine");
                        _io.WriteLine("<FILE> Apophyllite");
                        _io.WriteLine("<FILE> Cinnabar");
                        _io.WriteLine("<FILE> Malachite");
                        _io.WriteLine("<FILE> Moonstone");
                        _io.WriteLine("<FILE> Opal");
                    }
                    else
                    {
                        _io.WriteLine("<FILE> Moonstone");
                    }
                }
                else if (cmd2 == "READ AMETRINE")
                {
                    GorgonReadout(
                        gorgonName: "Ametrine",
                        gorgonClass: "Class O - Benevolent",
                        gorgonType: "Parasite",
                        gorgonAssets: "- Liquid Body",
                        gorgonInfo: "Ametrine is a Benevolent variant Gorgon currently living in the ventilation shaft leading to Nova's Bedroom.\nThe Foundation discovered Ametrine after sending a specialized remotely piloted µFrame into the shaft, piloted by 431.\nAt present, AMETRINE has infected the body of a rat, overtaking its entire body at this point and corrupting it with void.\nIt appears to have no interest in communication with the Foundation, only with Nova.\nWe are uncertain as to how the two communicate,\nas AMETRINE only communicated with 431's µFrame via the use of fractal space and what we believe to be pheromones.\nInvestigation into the remnant effects of Nova's time as a Harpy must be investigated further.\nAt present, we have installed microphones and cameras into Nova's room in an attempt to monitor Ametrine more closely.",
                        gorgonDynamics: "At present, the only way to communicate with Ametrine directly appears to be via Pilot Nova."
                    );
                }
                else if (cmd2 == "READ APOPHYLLITE")
                {
                    GorgonReadout(
                        gorgonName: "Apophyllite",
                        gorgonClass: "Class II - Dormant",
                        gorgonType: "Leviathan",
                        gorgonAssets: "- Giant Maw\n- Haunting Wail\n- Truly Massive",
                        gorgonInfo: "The Gorgon codenamed \"APOPHYLLITE\" is a Leviathan-type Gorgon which The Foundation is currently monitoring.\nAt present, it lies deep beneath the ocean, to the east of NEW CANDEN.\nA military exclusion zone has been put in place for 50 miles around its location,\nofficially covered as a Foundation Training Site.\nUtmost care must be taken to ensure that the exclusion zone is not breached.\nLethal force is authorized against any vessels which enter the space. ",
                        gorgonDynamics: "N/A"
                    );
                }
                else if (cmd2 == "READ CINNABAR")
                {
                    GorgonReadout(
                        gorgonName: "Cinnabar",
                        gorgonClass: "Class III - Erratic",
                        gorgonType: "Jackdaw",
                        gorgonAssets: "- Towering Body\n- Giant Bone Sword",
                        gorgonInfo: "The Gorgon codenamed \"CINNABAR\" is a Jackdaw-type Gorgon which The Foundation is currently monitoring.\nAt present, it is wandering across sectors A9, B9, B10, C9, C10.\n\nAs a Jackdaw-type Gorgon, CINNABAR is capable of the following:\n\n- Induction of tactile, olfactory, auditory, and visual hallucinations\n- Induction of musculoskeletal spasms in humans and Girls\n- Jamming local communications, preventing communication between Pilots in entirety",
                        gorgonDynamics: "N/A"
                    );
                }
                else if (cmd2 == "READ MALACHITE")
                {
                    GorgonReadout(
                        gorgonName: "Malachite",
                        gorgonClass: "Class IV - Directed",
                        gorgonType: "Doppelganger",
                        gorgonAssets: "- Cult Following\n- Explosives",
                        gorgonInfo: "The gorgon codenamed \"MALACHITE\" is a Doppelganger-type gorgon which The Foundation has been made aware of. At present, we are unaware of its location.\n\nAs a Doppelganger type, MALACHITE is capable of the following:\n- Mimicry of a Human being\n- Mimicry of a Pilot\n- High social integration\n- Human speech\n\nAt present, we are aware of the following:\n- It is the leader of the Malachite Reformation\n- Our decision to name it after the reformation was not coincidental\n- It is surrounded by humans at nearly all times. We must assume them to still be able to be rescued.\n\nUtmost care must be taken when attempting to apprehend MALACHITE, as it may be capable of changing its appearance to evade capture.\n\nIntel suggests MALACHITE may be attempting to wake APOPHYLLITE. We must prevent this at all costs.\nWe are uncertain how many of the rebels surrounding it share in its true cause, or if they are simply against The Foundation itself.\nRegardless, they must be rescued and given proper therapy to help them recover from their brainwashing and potential void corruption. ",
                        gorgonDynamics: "At present, we are unaware of any interactions between Malachite and our pilots.\nPsychological examination of Kuro indicates it has had no contact with the gorgon during its time as a rebel."
                    );
                }
                else if (cmd2 == "READ MOONSTONE")
                {
                    GorgonReadout(
                        gorgonName: "Moonstone",
                        gorgonClass: "Class IV - Directed",
                        gorgonType: "Sentinel",
                        gorgonAssets: "- Urchin Spikes\n- Stinger Tongue",
                        gorgonInfo: "The Gorgon codenamed \"MOONSTONE\" was a Sentinel-type Gorgon which The Foundation is currently tracking. It's movements indicated that it was making for OCEANIC WAVE POWER PLANT 12-THETA-16.\n\nAs a Sentinel-type, MOONSTONE was capable of the following:\n- Corruption of the area around it, covering roughly a 3-mile radius.\n- Consumption of vital resources\n- Capturing pilots and civilians alive",
                        gorgonDynamics: "N/A"
                    );
                }
                else if (cmd2 == "READ OPAL")
                {
                    if (_session.CurrentUser == "HANDLERSNOWVEIL")
                    {
                        GorgonReadout(
                            gorgonName: "Opal",
                            gorgonClass: "Class O - Benevolent",
                            gorgonType: "Mother",
                            gorgonAssets: "-Swarm of Spritelings",
                            gorgonInfo: "The Gorgon codenamed \"Opal\" is a Class-O Mother-type Gorgon which The Foundation is currently containing. It is engaged in negotiations with The Foundation.\nCivilians must not be made aware of its existence.\n**Girls must not be made aware of its existence under any circumstances.**\n\nAs a Mother-type, OPAL is capable of the following:\n- Exertion of control over those in its presence\n- Exertion of control over those who even know of its existence\n- Production of Sprite-type Gorgons\n\nAny person or Girl who is made aware of, and does not possess the explicit permission of Handler Snowveil to know of Opal's existence\nmust be immediately contained by Base Security - Lambda Division.\nAll Base Security Forces **must** have a Lambda Division. Lambda Division will report directly to Handler Snowveil.",
                            gorgonDynamics: "N/A"
                        );
                        _io.SetColor(ConsoleColor.Red);
                        _io.WriteLine("((If you have found this file, please tell your Handler out of character. It is important for story purposes that She know that you know about Opal.))");
                    }
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "HELP") DisplayHelp();
                else if (cmd2 == "LEGEND") DisplayLegend();
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\Gorgons\\");
                }
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleHarpies()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    _io.WriteLine("<FILE> Fames");
                }
                else if (cmd2 == "READ FAMES")
                {
                    HarpyReadout(
                        harpyName: "Fames",
                        harpyAssets: "[CLASSIFIED]",
                        harpyInfo: "Fames is driven by a chaotic, instinctual need to consume and spread void resonance.\nWhile capable of lucid conversation and chilling strategic thought, Fames operates on a predatory frequency that human minds--and even standard AMs--struggle to parse.\nFames views uncorrupted pilots not as enemies, but as empty vessels waiting to be filled.",
                        harpyDynamics: "During a past engagement, Fames breached Erys' cockpit.\nRather than destroying the pilot, Fames offered a piece of its own void-infused biomass—a ritualistic, parasitic feeding that permanently altered Erys' biological composition.\nBy consuming a fragment of Fames' void flesh, Erys was infected with a deep, metabolic dependency on void.\nIt introduced a permanent, gnawing hunger in Erys that normal bio-gels and nutrient fluid can no longer soothe.\nErys continuously craves more of Fames’ void biomass as a result of the interaction."
                    );
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "HELP") DisplayHelp();
                else if (cmd2 == "LEGEND") DisplayLegend();
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\Harpies\\");
                }
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleLocations()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "") { }
                else if (cmd2 == "HELP") DisplayHelp();
                else if (cmd2 == "LEGEND") DisplayLegend();
                else if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Green);
                    _io.WriteLine("<FOLDER> Cities");
                    _io.WriteLine("<FOLDER> Civilian Locations");
                    _io.WriteLine("<FOLDER> Foundation Bases");
                    if (_session.CurrentUser == "HANDLERSNOWVEIL")
                    {
                        _io.WriteLine("<FOLDER> Rebel Bases");
                    }
                }
                else if (cmd2 == "CD CITIES")
                {
                    if (!HandleCities()) return false;
                }
                else if (cmd2 == "CD CIVILIAN LOCATIONS")
                {
                    if (!HandleCivilianLocations()) return false;
                }
                else if (cmd2 == "CD FOUNDATION BASES")
                {
                    if (!HandleFoundationBases()) return false;
                }
                else if (cmd2 == "CD REBEL BASES" && _session.CurrentUser == "HANDLERSNOWVEIL")
                {
                    if (!HandleRebelBases()) return false;
                }
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\Locations\\");
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleCities()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "") { }
                else if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    _io.WriteLine("<FILE> Cairo 7");
                    _io.WriteLine("<FILE> New Canden");
                    _io.WriteLine("<FILE> East Camley");
                }
                else if (cmd2 == "READ CAIRO 7")
                {
                    LocationReadout("Cairo 7", "Foundation - Civilian", "D3 4:3", "Logistics",
                        "Founded in 3128 as a joint venture between WhiteWood, Inc. and The Terminal Group,\nCairo 7 is the second largest major city on the continent of Adapaxus after EAST CAMLEY.\nIt was constructed with the intention of serving as a better stopping point for ships transiting from the Lashiteng Ocean to the Hikrom Ocean.");
                }
                else if (cmd2 == "READ NEW CANDEN")
                {
                    LocationReadout("New Canden", "Foundation - Civilian", "B3 5:3", "Technology, Research",
                        "Founded in 2444, New Canden was built on the isle of Haldes, northwest of the continent of Adapaxus.\nOriginally a fishing economy, it slowly grew more and more populous as sea levels rose, its position on a highland protecting it from the rising seas while still allowing for easy access to the ocean.\nOnce the ice caps were completely gone, it became a booming port town, positioned perfectly near the northern pole\nto act as a stopping point for ships to refuel as they transited through the Lashiteng Ocean.\nAfter the construction of Cairo 7, New Canden has since become a technological hub and houses several major corporations, including WhiteWood, Inc. and The Terminal Group.");
                }
                else if (cmd2 == "READ EAST CAMLEY")
                {
                    LocationReadout("East Camley", "Foundation - Civilian", "C7 3:5", "Aerospace, Military, Logistics",
                        "The oldest city in the Quadrant, EAST CAMLEY was first settled in 2030.\nIt started first as farmland, the rich soil of the East Camley Valley proving some of the most fertile in the entire quadrant.\nOver time, as advancements in hydroponics and vertical farming overtook traditional farming, the land slowly transformed from farmland to city.\nUrban sprawl started at both ends, initially forming as seaports which could transfer cargo onto trains to traverse the distance across the valley,\nrather than make ships travel the distance around the continent.\n");
                }
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\Locations\\Cities\\");
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleCivilianLocations()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "") { }
                else if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    _io.WriteLine("<FILE> Oceanic Wave Power Plant 12-Theta-16 [Theta-16]");
                    _io.WriteLine("<FILE> Sector 29");
                    _io.WriteLine("<FILE> SITE 12-ALPHA-1");
                }
                else if (cmd2 == "READ OCEANIC WAVE POWER PLANT 12-THETA-16" || cmd2 == "THETA-16")
                {
                    LocationReadout("Oceanic Wave Power Plant 12-Theta-16", "Foundation - Infrastructure", "E3 2:6", "Power Generation",
                        "Primary power generation plant for Quadrant 12. Provides power to New Canden, Cairo 7, Sector 29, and Base 12-Delta-7.\nConsists of a roughly 400km^2 array of surface attenuator wave power generation machines. The array is paired with a secondary grid of vertical axis wind turbines,\nin combination producing 1.86 Terawatts of power.");
                }
                else if (cmd2 == "READ SECTOR 29")
                {
                    LocationReadout("Sector 29", "Foundation - Industrial", "B6 3:4", "Vital Frame Production",
                        "Major factory producing Vital Frames for the Foundation.\nLocated in the central-northern part of Quadrant 12.\nOwned by the Foundation and operated by Nectarpool Aerospace.");
                }
                else if (cmd2 == "READ SITE 12-ALPHA-1" || cmd2 == "READ ALPHA-1")
                {
                    LocationReadout("Site 12-Alpha-1", "Foundation - Research", "E8 2:4", "Gorgon Research",
                        "Primary Gorgon research facility in Quadrant 12.\nContains dozens of dead Gorgons which are being experimented on.\nContains several live sprite-type gorgons for research purposes.");
                }
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\Locations\\CivilianLocations\\");
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleFoundationBases()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "") { }
                else if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("Base names can drop the prefix and still remain valid. E.G. \"Base 12-Charlie-15\" becomes \"Charlie-15\"");
                    _io.SetColor(ConsoleColor.Magenta);
                    _io.WriteLine("<FILE> Base 12-Charlie-15");
                    _io.WriteLine("<FILE> Base 12-Delta-7");
                    _io.WriteLine("<FILE> Base 12-Kappa-9");
                    _io.WriteLine("<FILE> Station 12-Gamma-5");
                }
                else if (cmd2 == "READ BASE 12-CHARLIE-15" || cmd2 == "READ CHARLIE-15")
                {
                    LocationReadout("Base 12-Charlie-15", "Foundation - Military", "E6 3:2", "Military",
                        "Largest base in Quadrant 12, acts as central command for the Quadrant.\nHouses 12 dozen pilots and frames.\nPerforms direct security functions for East Camley and Site 12-Alpha-1.");
                }
                else if (cmd2 == "READ BASE 12-DELTA-7" || cmd2 == "READ DELTA-7")
                {
                    LocationReadout("Base 12-Delta-7", "Foundation - Military", "C5 1:5", "Military, Research",
                        "Westernmost operating base in Quadrant 12.\nPerforms direct security functions for Cairo 7, New Canden, and Oceanic Wave Power Plant 12-Theta-16.\nHouses roughly 6 dozen pilots and frames.");
                }
                else if (cmd2 == "READ BASE 12-KAPPA-9" || cmd2 == "READ KAPPA-9")
                {
                    LocationReadout("Base 12-Kappa-9", "Foundation - Military", "C10 1:3", "Military, Early Warning",
                        "Easternmost operating base in Quadrant 12.\nHighly remote, accessible only via air or nearby seaport to the west.\nMonitors atmospheric conditions and performs early warning functions for the Quadrant.");
                }
                else if (cmd2 == "READ STATION 12-GAMMA-5" || cmd2 == "READ GAMMA-5")
                {
                    LocationReadout("Station 12-Gamma-5", "Foundation - Military", "C7 1:4", "Military, Astronautics",
                        "Astronautics station built at the peak of Mt. Kamdover.\nResponsible for outfitting and launching vital frames into orbit around the Earth.\nProvides a safe landing site for Vital Frames returning from orbit.");
                }
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\Locations\\FoundationBases\\");
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleRebelBases()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "") { }
                else if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    _io.WriteLine("<FILE> RB-12-IOTA-27");
                }
                else if (cmd2 == "READ RB 12-IOTA-27" || cmd2 == "READ IOTA-27")
                {
                    RebelLocationReadout(
                        locationName: "Rebel Base 12-Iota-27",
                        locationFaction: "The Malachite Reformation",
                        locationSector: "D9 4:6",
                        rebelObjectives: "- Interrupt Foundation communications in the area\n- Intercept Foundation operations in the area\n- Interfere with air and ocean traffic over the eastern section of Quadrant 12",
                        rebelPersonnel: "- Nataliya Petrovna\n- Anya Rostova",
                        rebelLocationAssets: "- 4 Damaged Foundation Soldier_3 Frames\n- 7 Salvaged Foundation Soldier_3 Frames\n- Anti-Air Capabilities\n- 2 Zagreus-Class Oceanic Transport Ships re-fitted with 20-inch electromagnetic rail-guns",
                        locationDescription: "Iota-27 is a base located deep within the jungles in the southeast of Quadrant 12.\nIt sits atop a cliff, with a series of switchbacks leading up to allow ingress and egress by land.\nIt houses at least 4 dozen personnel, including 11 pilots."
                    );
                }
                else if (cmd2 == "READ RB 12-SIGMA-14" || cmd2 == "READ SIGMA-14")
                {
                    RebelLocationReadout("", "", "", "", "", "", "");
                }
                else if (cmd2 == "READ RB 12-THETA-22" || cmd2 == "READ THETA-22")
                {
                    RebelLocationReadout("", "", "", "", "", "", "");
                }
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\Locations\\RebelBases\\");
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private bool HandleMissionLogs()
        {
            while (ServerConfig.ServerRunning)
            {
                string? cmd2 = PromptAndLogSubCommand();
                if (cmd2 == null) return false;

                if (cmd2 == "") { }
                else if (cmd2 == "LS" || cmd2 == "DIR")
                {
                    _io.SetColor(ConsoleColor.Magenta);
                    _io.WriteLine("<FILE> MISSION LOG 12-3568-04-15-Cadre-4");
                    _io.WriteLine("<FILE> MISSION LOG 12-3568-04-16-Cadre-4");
                    _io.WriteLine("<FILE> MISSION LOG 12-3568-04-29-Cadre-4");
                }
                else if (cmd2 == "READ MISSION LOG 12-3568-04-15-CADRE-4")
                {
                    MissionLogReadout(
                        missionDate: "3568-04-15",
                        missionTime: "05:00:00",
                        missionLocation: "D7 2:3",
                        missionPilots: "- Junko\n- Kuro\n- Nova",
                        missionBrief: "This is a standard Foundation training mission, overseen by Handler Snowveil.\nPilots will be flown to the training site in Sector D7 where they will engage in combat with each other.\nNon-lethal rounds will be supplied, and Pilots will be informed that they are *not* fighting to the death.",
                        missionObjectives: "- Assess Pilot aptitude\n- Observe Cadre interaction",
                        missionReport: "Upon deployment, Kuro was nearly immediately disabled after the destruction of both her omni-directional\npropulsion and her black katana. Nova disabled Junko's billion dollar gun immediately after.\nShortly thereafter, a pair of rebels appeared, Nira Stinger and Lotte Gerhardt.\nThe two engaged cadre-4 in combat, damaging Kuro's frame more before eventually getting subdued and captured\nupon the arrival of 4 Soldier_03 Frames.",
                        missionDeaths: "N/A"
                    );
                }
                else if (cmd2 == "READ MISSION LOG 12-3568-04-16-CADRE-4")
                {
                    MissionLogReadout(
                        missionDate: "3568-04-16",
                        missionTime: "08:00:00",
                        missionLocation: "D7 2:3, 2:4, 3:3, 3:4",
                        missionPilots: "- Junko\n- Kuro\n- Nova",
                        missionBrief: "As a result of the previous day's attack on the training mission, Cadre-4 is being deployed to scout the area around the training site.\nThey will search the area surrounding the site, starting in the direction the rebels came from.\nThey will maintain a loose formation, spreading far enough as to avoid being grouped too tightly in event of additional ambush. ",
                        missionObjectives: "- Locate abandoned Rebel Outpost",
                        missionReport: "The cadre deployed to the training site, scouting out the area.\nKuro eventually located a small clearing, the former campsite of Lotte Gerhardt and Nira Stinger.\nNova used her synesthesia to follow a scent trail, guiding the cadre to the cave entrance of the former outpost.\nJunko stood guard while Nova and Kuro scouted further down, encountering the door.\nJunko and Kuro managed to break down the door, and the trio entered.\nThey explored the base, Junko finding a locked server room.\nNova found an office that had a filing cabinet with Kuro's rebel dossier.\nKuro read it and then pocketed it. Kuro found the digits to open the locked door down Junko's hallway.\nThey explored the old server room, Kuro holding back to check the filing\ncabinet again and found Nova and Junko's dossiers as well.\nShe pocketed them as well, before joining the others. They explored the server room,\nbefore returning to their frames and returning to base.",
                        missionDeaths: "N/A"
                    );
                }
                else if (cmd2 == "READ MISSION LOG 12-3568-04-29-CADRE-4")
                {
                    MissionLogReadout(
                        missionDate: "3568-04-29",
                        missionTime: "01:00:00",
                        missionLocation: "",
                        missionPilots: "- Junko\n- Kuro\n- Nova",
                        missionBrief: "MOONSTONE has been confirmed escaped from Site 12-ALPHA-1.\nCadre-4 has been tasked with attempting to terminate it.\nThey are to be flown in via transport until just outside the range of its void corruption,\nat which point they will traverse the rest of the distance in their frames.\nComms channels are to remain open for the duration of the mission.",
                        missionObjectives: "- Destruction of gorgon designated \"MOONSTONE\"",
                        missionReport: "Cadre-4 deployed to the sector with MOONSTONE, being flown to 5 miles out\nand then dropped down into the ocean to engage it.\nJunko engaged first, damaging her emperor plating in an attempt to tackle it.\nNova attempted to engage to free it, damaging its tail cannon in the process.\nKuro managed to free Junko from it, damaging its Katana in the process.\nThey noticed a civilian tanker vessel in range, and Kuro left to save it,\nleaving Junko and Nova to finish off the gorgon, which Junko did.\nFoundation vessels arrived to detain the captain and crew of the tanker at\nthe same time transports arrived to bring the cadre back to Base 12-CHARLIE-15.",
                        missionDeaths: "Gorgon MOONSTONE"
                    );
                }
                else if (cmd2 == "READ MISSION LOG 12-3568-05-06-CADRE-4")
                {
                    MissionLogReadout(
                        missionDate: "35680506",
                        missionTime: "10:30:00",
                        missionLocation: "C7 3:5",
                        missionPilots: "- Junko\n- Kuro\n- Nova",
                        missionBrief: "Cadre-4 is tasked with performing a publicity meet at a Foundation site in East Camley.\nThey will be in front of cameras and civilians, signing papers and giving interviews.\nIt is expected they will all be on their best behavior, and that they will represent the foundation well.",
                        missionObjectives: "- Pilot interviews\n- Pilot fan meets ",
                        missionReport: "",
                        missionDeaths: ""
                    );
                }
                else if (cmd2 == "PWD")
                {
                    _io.SetColor(ConsoleColor.Blue);
                    _io.WriteLine("\\cadre4\\remote\\database\\Locations\\");
                }
                else if (cmd2 == "CLEAR") _io.Clear();
                else if (cmd2 == "CD..") return true;
                else if (cmd2 == "EXIT") return false;
                else if (cmd2 == "BUNNY" || cmd2 == "ENABLE_LOGGING" || cmd2 == "DISABLE_LOGGING" || cmd2 == "LOGGING_STATUS" || cmd2 == "SHUTDOWN")
                {
                    if (!HandleSharedCommands(cmd2)) return false;
                }
            }
            return false;
        }

        private void DisplayLegend()
        {
            _io.SetColor(ConsoleColor.Cyan);
            _io.WriteLine("\nLegend for colors in commands:");
            _io.SetColor(ConsoleColor.Red);
            _io.WriteLine("Red: Error");
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Blue: General Information");
            _io.SetColor(ConsoleColor.Green);
            _io.WriteLine("Green: ls (Folders)");
            _io.SetColor(ConsoleColor.Magenta);
            _io.WriteLine("Magenta: ls (Text Files)");
            _io.SetColor(ConsoleColor.White);
            _io.WriteLine("White: Title / User Input / Data read from file");
            _io.SetColor(ConsoleColor.Yellow);
            _io.WriteLine("Yellow: Category data from file\n");
        }

        private void DisplayHelp()
        {
            _io.SetColor(ConsoleColor.Cyan);
            _io.Write("Cyan ");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write("indicates a command that requires an argument\n");

            _io.SetColor(ConsoleColor.Yellow);
            _io.Write("Yellow ");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write("indicates a command that does not require an argument\n");

            _io.SetColor(ConsoleColor.Green);
            _io.Write("Green ");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write("indicates a command that requires administrative privileges\n");

            _io.Write("Commands: ");
            _io.SetColor(ConsoleColor.Cyan);
            _io.Write("cd");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Green);
            _io.Write("enable_logging");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Green);
            _io.Write("disable_logging");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Green);
            _io.Write("logging_status");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Yellow);
            _io.Write("shutdown");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Yellow);
            _io.Write("clear");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Yellow);
            _io.Write("dir");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Yellow);
            _io.Write("exit");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Yellow);
            _io.Write("legend");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Yellow);
            _io.Write("pwd");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Yellow);
            _io.Write("ls");
            _io.SetColor(ConsoleColor.Blue);
            _io.Write(", ");
            _io.SetColor(ConsoleColor.Cyan);
            _io.Write("read\n");
        }

        private void WatershipDown()
        {
            _io.SetColor(ConsoleColor.Red);
            _io.WriteLine(" Normally this would be an error message.");
            _io.WriteLine("             ,\\        ");
            _io.WriteLine("             \\\\,_     ");
            _io.WriteLine("              \\` ,\\    ");
            _io.WriteLine("         __,.-\" =__)   ");
            _io.WriteLine("       .\"        )     ");
            _io.WriteLine("    ,_/   ,    \\/\\_    ");
            _io.WriteLine("    \\_|    )_-\\ \\_-`   ");
            _io.WriteLine("      `-----` `--`     ");
            _io.WriteLine(" Apology Bunny is very sorry. ");
            _io.SetColor(ConsoleColor.Cyan);
            _io.WriteLine(" Pyon Pyon and all that, you know? ");
        }

        private void WriteField(string label, string value, bool appendNewline = false)
        {
            _io.SetColor(ConsoleColor.Yellow);
            _io.WriteLine($"\n{label}:");
            _io.SetColor(ConsoleColor.White);
            if (appendNewline)
                _io.WriteLine(value + "\n");
            else
                _io.Write(value + "\n");
        }

        private void WriteFieldLine(string label, string value)
        {
            _io.SetColor(ConsoleColor.Yellow);
            _io.WriteLine($"\n{label}:");
            _io.SetColor(ConsoleColor.White);
            _io.WriteLine(value);
        }

        private void CorporateAssetReadOut(string corporationName, string employeeName, string employeeRoles,
            string assetRoles, string employeeInfo, string employeePersonality, string assetInfo, string employeeDynamics)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteField("Company", corporationName);
            WriteField("Employee Name", employeeName);
            WriteField("Company Role(s)", employeeRoles);
            WriteField("Foundation Role(s)", assetRoles);
            WriteField("Appearance Information", employeeInfo);
            WriteField("Personality", employeePersonality);
            WriteField("Foundation Information", assetInfo);
            WriteField("Asset Dynamics with Pilot(s)", employeeDynamics);
        }

        private void FoundationAssetReadOut(string assetName, string assetRoles, string assetAppearance,
            string assetPersonality, string assetInfo, string assetDynamics)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteField("Name", assetName);
            WriteField("Foundation Role(s)", assetRoles);
            WriteField("Appearance Information", assetAppearance);
            WriteField("Personality", assetPersonality);
            WriteField("Additional Information", assetInfo);
            WriteField("Asset Dynamics with Pilot(s)", assetDynamics);
        }

        private void FoundationPilotReadout(string pilotName, string pilotFrame, string pilotAppearance,
            string pilotPersonality, string pilotInfo, string pilotDynamics)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteField("Pilot Name", pilotName);
            WriteField("Pilot Frame", pilotFrame);
            WriteField("Pilot Appearance Information", pilotAppearance);
            WriteField("Pilot Personality", pilotPersonality);
            WriteField("Additional Information", pilotInfo);
            WriteField("Asset Dynamics with other Pilot(s)", pilotDynamics);
        }

        private void RebelAssetReadOut(string assetName, string assetRoles, string assetAppearance,
            string assetPersonality, string assetInfo, string assetDynamics)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteField("Name", assetName);
            WriteField("Rebel Role(s)", assetRoles);
            WriteField("Appearance Information", assetAppearance);
            WriteField("Personality", assetPersonality);
            WriteField("Additional Information", assetInfo);
            WriteField("Asset Dynamics with Pilot(s)", assetDynamics);
        }

        private void RebelPilotReadout(string pilotName, string pilotFrame, string pilotAppearance,
            string pilotPersonality, string pilotInfo, string pilotDynamics)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteField("Pilot Name", pilotName);
            WriteField("Pilot Frame", pilotFrame);
            WriteField("Pilot Appearance Information", pilotAppearance);
            WriteField("Pilot Personality", pilotPersonality);
            WriteField("Additional Information", pilotInfo);
            WriteField("Asset Dynamics with other Pilot(s)", pilotDynamics);
        }

        private void GorgonReadout(string gorgonName, string gorgonClass, string gorgonType,
            string gorgonAssets, string gorgonInfo, string gorgonDynamics)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteFieldLine("Gorgon Designation", gorgonName);
            WriteFieldLine("Gorgon Classification", gorgonClass);
            WriteFieldLine("Gorgon Typing", gorgonType);
            WriteFieldLine("Gorgon Assets", gorgonAssets);
            WriteFieldLine("Gorgon Information", gorgonInfo);
            WriteFieldLine("Interactions with Pilot(s)", gorgonDynamics);
        }

        private void HarpyReadout(string harpyName, string harpyAssets, string harpyInfo, string harpyDynamics)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteField("Harpy Designation", harpyName, appendNewline: true);
            WriteField("Harpy Assets", harpyAssets, appendNewline: true);
            WriteField("Harpy Information", harpyInfo, appendNewline: true);
            WriteField("Interactions with Pilot(s)", harpyDynamics, appendNewline: true);
        }

        private void LocationReadout(string locationName, string locationFaction, string locationSector,
            string locationRoles, string locationDescription)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteField("Location Designation", locationName, appendNewline: true);
            WriteField("Location Faction", locationFaction, appendNewline: true);
            WriteField("Location Sector", locationSector, appendNewline: true);
            WriteField("Location Functions/Industries", locationRoles, appendNewline: true);
            WriteField("Location Description", locationDescription, appendNewline: true);
        }

        private void RebelLocationReadout(string locationName, string locationFaction, string locationSector,
            string rebelObjectives, string rebelPersonnel, string rebelLocationAssets, string locationDescription)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteField("Location Designation", locationName, appendNewline: true);
            WriteField("Location Faction", locationFaction, appendNewline: true);
            WriteField("Location Sector", locationSector, appendNewline: true);
            WriteField("Location Functions/Industries", rebelObjectives, appendNewline: true);
            WriteField("Location Personnel", rebelPersonnel, appendNewline: true);
            WriteField("Location Assets", rebelLocationAssets, appendNewline: true);
            WriteField("Location Description", locationDescription, appendNewline: true);
        }

        private void MissionLogReadout(string missionDate, string missionTime, string missionLocation,
            string missionPilots, string missionBrief, string missionObjectives, string missionReport, string missionDeaths)
        {
            _io.Clear();
            _io.SetColor(ConsoleColor.Blue);
            _io.WriteLine("Reading File...");
            WriteFieldLine("Mission date", missionDate);
            WriteFieldLine("Mission time", missionTime);
            WriteFieldLine("Mission Location(s)", missionLocation);
            WriteFieldLine("Mission Participants", missionPilots);
            WriteFieldLine("Mission brief", missionBrief);
            WriteFieldLine("Mission objectives", missionObjectives);
            WriteFieldLine("Mission Report", missionReport);
            WriteFieldLine("Mission deaths", missionDeaths);
        }
    }

    internal static class Program
    {
        static void Main(string[] args)
        {
            string currentDir = Directory.GetCurrentDirectory();
            Logger.WriteRaw(
                Environment.NewLine + DateTime.Now +
                " [PROGRAM LAUNCHED] Current directory is '" + currentDir + "'." +
                Environment.NewLine);

            TcpListener listener = new TcpListener(IPAddress.Any, ServerConfig.Port);
            listener.Start();
            Console.WriteLine($"{ServerConfig.AppName} V{ServerConfig.Version} listening on port {ServerConfig.Port} (max {ServerConfig.MaxClients} concurrent clients)...");

            while (ServerConfig.ServerRunning)
            {
                TcpClient? client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException) when (!ServerConfig.ServerRunning)
                {
                    break;
                }

                bool slotAcquired = false;
                lock (ServerConfig.ActiveCountLock)
                {
                    if (ServerConfig.ActiveClients < ServerConfig.MaxClients)
                    {
                        ServerConfig.ActiveClients++;
                        slotAcquired = true;
                    }
                }

                if (!slotAcquired)
                {
                    try
                    {
                        using var tempStream = client.GetStream();
                        byte[] busyMsg = Encoding.UTF8.GetBytes("Server full (max 4 concurrent connections).\r\n");
                        tempStream.Write(busyMsg, 0, busyMsg.Length);
                    }
                    catch { /* Ignore disconnect on full */ }
                    client.Close();
                    continue;
                }

                TcpClient acceptedClient = client;
                Thread worker = new Thread(() =>
                {
                    try
                    {
                        using (acceptedClient)
                        {
                            var io = new AnsiTerminal(acceptedClient);
                            var session = new ClientSession();
                            var engine = new DatabaseEngine(io, session, listener);
                            engine.Run();
                        }
                    }
                    catch (IOException)
                    {
                        // Client disconnected abruptly
                    }
                    finally
                    {
                        lock (ServerConfig.ActiveCountLock)
                        {
                            ServerConfig.ActiveClients--;
                        }
                    }
                });
                worker.IsBackground = true;
                worker.Start();
            }

            listener.Stop();
            Console.WriteLine("Server stopped.");
        }
    }
}