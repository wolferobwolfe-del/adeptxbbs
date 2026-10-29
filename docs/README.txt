AdeptXBBS for Windows  v1.20 Alpha-1
====================================
(C)opyright 2026 by Robert Wolfe & Lone Wolfe Software. All Rights Reserved.
Program Written by Robert Wolfe <rwolfe@twc.com>
Support BBS - <http://brinkbbs.org>

A Windows (32-bit and 64-bit) edition of AdeptXBBS, the classic OS/2 BBS,
rebuilt from the ground up with a built-in telnet server, a binkp/1.1
FidoNet mailer, a nodelist compiler and internet email with smarthost
support. It reads the original AdeptXBBS control and data files, so an
OS/2 Adept system can be moved across.


CONTENTS OF THE INSTALL DIRECTORY (default C:\AdeptX)
----------------------------------------------------
  AdeptX.exe         The BBS server (console or Windows service) and tools
  AdeptNL.exe        Nodelist compiler
  AdeptX.Core.dll    Shared engine
  AdeptX.ini         Main configuration (see CONFIG.txt)
  System\            Message_Areas, File_Areas, Library_Areas, Groups,
                     Addresses, Computers, Trashcan, Phonecan, Quotes,
                     Language.Text  (all in AdeptXBBS format)
  Menus\             *.Menu files (AdeptXBBS 1.09 BEGINMENU format; the
                     older 1.07 comma format is also read)
  Text\              *.ASC / *.ANS / *.AVT / *.RIP display files
  Message_Bases\     <Area>.Data / .Text / .Index / .LMR message bases
  Files\             File.Data / File.Paths / File.Descriptions + file dirs
  Mailer\            Links.Ctl, *.OK file-request lists, inbound/outbound,
                     NodeList\
  Events\            Events.Text (AdeptXBBS event format)
  Internet\SMTPOut\  Outbound internet mail queue
  IMail\             Drop directory for RFC-822 messages (SMTP2Adept style)
  LogFiles\          AdeptX-yyyymmdd.log, Callers.Log
  GateKpr.Ctl, Area.Control   GateKeeper-compatible tosser configuration
  Users              The user base (AdeptXBBS USER records)


FEATURES
--------
BBS / telnet
  * Built-in telnet server (RFC 854 with NAWS window size, terminal type,
    binary mode) and Adept's raw "socket server" port; IPv4 and IPv6.
  * Multi-node (Nodes= in AdeptX.ini), per-IP connection limit, idle and
    time-limit enforcement, events can shorten calls before forced events.
  * AdeptXBBS menu engine: goto / gosub (9 deep) / return / forced-return /
    auto-execute menus, menu passwords, all item restrictions (security
    levels, flags, age, time of day, calls, posts, uploads/downloads,
    group, gender), MENUFLAGS (quotes, first-on-enter, both).
  * Supported menu types: 0-7, 10/11 (REXX via an external interpreter),
    15, 16, 17, 20, 25, 26, 28, 41-43, 45-53, 55, 60-65, 70-78, 84-86, 90,
    91, 100-107, 110, 111, 119-122, 130-168, 190-193, 200, 201, 300, 303,
    400, 601-632, 656, 700-704, 800-815 (doors), 900, 950, 999, 1000-1002.
  * Language.Text prompts with [Str][Log][Ans][Asc][Clr][8bt][Cvt][Mta]
    [Pse][Cls][Exp][Twt][Nov] codes and printf arguments; the AdeptXBBS
    {xx meta variables (system, user, message, file, time, colour...).
  * Text display picks .RIP/.AVT/.ANS/.ASC per caller, news files, bulletins,
    LoginN / WelcomeN / LevelNN / group / birthday screens, Trashcan and
    Phonecan screening, Quotes.
  * Messages: read with prompting, new-message scan, quick scan, header scan,
    text search, global and tagged-area scans, personal mail check at logon,
    replies with quoting (also reply-by-netmail * and reply-by-email ~),
    line editor with word wrap, private/anonymous/real-name area rules.
  * Files: list (newest/A-Z), search, new files, download batch, uploads with
    FILE_ID.DIZ, ZIP archive viewing, built-in XMODEM, XMODEM-1K, YMODEM
    batch and YMODEM-G; external protocols (e.g. ZMODEM) via [Protocols].
  * Who's online, user list, user statistics, user setup, time bank, page
    sysop, internode messages and multi-channel teleconference chat (the
    replacement for OS/2 CServer.exe).
  * Doors: DOOR.SYS, DORINFO1.DEF, DORINFOn.DEF and DOOR32.SYS drop files in
    System\LineN; socket-handle doors (type 801, {H0 meta = socket handle,
    DOOR32 style) and stdin/stdout doors (types 800/802/803).

FidoNet
  * binkp/1.1 mailer, incoming and outgoing, IPv4 and IPv6:
      - CRAM-MD5 and CRAM-SHA1 authentication (FTS-1027), plain passwords
        optional
      - NR (non-reliable mode / resume), ND and NDA (no-dupes)
      - MB (multiple batches, binkp/1.1)
      - CRYPT (binkd-compatible session encryption)
      - EXTCMD + GZ (zlib) compressed file transfer
      - M_GET / M_SKIP handling, partial-file resume, busy (.bsy) locking
      - file requests (.REQ) answered from Mailer\PASSWORD.OK, PUBLIC.OK
        and UNLISTED.OK (Adept's magic-name and directory format)
    Interoperability tested against binkd 1.1a in both directions.
  * BinkleyTerm-style outbound (Mailer\Outbound_Mail, zones, points,
    crash/direct/hold/normal/immediate flavours).
  * Built-in tosser/scanner reading GateKpr.Ctl and Area.Control: type 2+
    packets, ZIP bundles, echomail with SEEN-BY/PATH, dupe checking,
    forwarding to downlinks, passthru areas, auto-created areas, netmail
    import/routing (ROUTE lines, links, uplink), Via lines, packet
    passwords, bad-mail area, AreaFix (+/-TAG, %LIST, %QUERY).
  * Built-in nodelist compiler: NODELIST.### + NODEDIFF.### (plain or ZIP),
    FTS-5000 CRC check, pointlists (Boss/Point), IBN / INA / IP / IPV6 flags,
    f<node>.n<net>.z<zone>.binkp.net fallback. AdeptNL.exe or
    "AdeptX NODELIST".

Internet email
  * SMTP server on port 25 for mail addressed to BBS users
    (First.Last@your.domain, handle, or POP login; postmaster/abuse/sysop
    aliases). Unknown users and relaying are refused.
  * Authenticated submission on port 587 (AUTH PLAIN/LOGIN with the BBS
    password) so users' own mail programs can send through the BBS.
  * POP3 server on port 110 (UIDL, TOP, DELE) serving each user's mail.
  * Optional STARTTLS / STLS and implicit TLS ports with a PFX certificate.
  * Outbound queue with delivery through a SMARTHOST (AUTH PLAIN/LOGIN,
    STARTTLS or implicit TLS, IPv4/IPv6) or directly to the recipient's MX,
    retries and bounce messages back to the BBS user.
  * Users write internet mail on the BBS in the Internet E-Mail message area
    (addressed to name@domain) and read incoming mail there. Mail dropped
    as RFC-822 files into IMail\ is imported (SMTP2Adept compatibility).

System
  * Runs as a console program or as a Windows service (AdeptX /INSTALL),
    with an interactive sysop console (WHO, STATUS, SEND, KICK, POLL, TOSS,
    SCAN, NODELIST, SENDMAIL, RELOAD, QUIT).
  * Events\Events.Text scheduler: external commands or the internal
    @POLL / @POLLALL / @TOSS / @SCAN / @MAIL / @NODELIST / @SENDMAIL / @PACK /
    @RELOAD / @SHUTDOWN commands; FLAGS 1024 (wait) and 32768 (shutdown).
  * Separate 32-bit (x86) and 64-bit (x64) builds and installers.


COMMAND LINE
------------
  AdeptX                        run the BBS (console)
  AdeptX /NODES 8               override the node count
  AdeptX /SETUP                 create directories and default files
  AdeptX /INSTALL | /UNINSTALL  Windows service (named AdeptXBBS)
  AdeptX POLL 1:261/1           call a node now (scans first, tosses after)
  AdeptX POLLALL | TOSS | SCAN | MAIL | NODELIST | SENDMAIL
  AdeptX USER LIST | ADD "Name" password [group] | PASSWORD "Name" pw |
              SYSOP "Name" | GROUP "Name" n | LOCK|UNLOCK|DELETE "Name"
  AdeptX PACK [area#|ALL] [keep-last] [max-age-days]
  AdeptX FILEIMPORT             add FILES.BBS / disk files to File.Data
  AdeptX /ROOT <dir> ...        use another BBS directory (or SET ADEPT=dir)
  AdeptNL COMPILE | APPLY | FIND addr | SEARCH text | BINKP | STATS | EXPORT
  OS/2 Adept switches (/DONTSLAM, /NOCHAT, /NOINIT n, ...) are accepted and
  ignored.

See CONFIG.txt for configuration and file formats, RELEASE-NOTES.txt for
what is and is not implemented in this release.
