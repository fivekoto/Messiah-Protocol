# Messiah: a short guide

*[Back to the main page](../README.md)*

You do not need to be technical to use Messiah. It watches what programs do and tells you when something is worth a
look. You decide what happens next.

## The first days

1. **Install it** ([how](../README.md#-install)). Messiah then sits by the clock. Click its icon to open it.
2. **Let it learn.** For the first 3 days it learns what is normal on your computer. New ordinary things are written down
   quietly. Red signals are shown from the first minute.
3. **Use your computer as usual.** There is nothing you have to set up.

## The start page

<img src="images/status.png" alt="The start page: the shield, the programs around it, the newest red signal and what happened today" width="100%">

The shield is your computer. Around it are the programs that are busiest now.

| You see | It means |
|---|---|
| Blue dots | data coming from the internet |
| Orange dots | data going to the internet |
| Green dots | the program is reading your files |
| A **red, pulsing** program with a number | red signals you have not looked at; look now |
| A **yellow** program with a number | yellow signals; look when you have time |
| A red cross on a broken line | you blocked this program's internet |

- **Point at a program** for a short summary. **Click it** for everything about it; its signals then count as seen.
- **What happened today** lists the day's signals by program. Click a line to open it.
- **Click an hour** below the list to see what happened then.

Dots show that data moves, not how much. The exact amounts are in **Traffic**.

## You got a signal

Do not panic: a signal means "look at this", not "you have a virus". Each one says **what happened**, **why it matters** and
**what to do**.

- 🔴 **Red**: looks like something harmful. Look now.
- 🟡 **Yellow**: new or unusual. Often it is something you just did.
- ⚪ **Grey**: only for the history.

Ask yourself: **do I know this program, and was I doing this just now?**

| Your answer | What to do |
|---|---|
| Yes, that was me | Nothing. Close the signal. |
| I know it, but why did it do this? | Press **See its history**. |
| I do not know it, and it sends data out | Press **Block its internet**, then **Stop**. Unsaved work in that program is lost. |
| I am not sure | **Block its internet**. You can give it back in **Settings → Measures**. |

If passwords or keys were opened by a program you do not know, change those passwords, best from another device. Then
check the computer with your antivirus: Messiah stops a program but does not remove it.

> **Careful with "This is normal".** The same thing will not raise a signal again. For "sent data out" it holds only for the folder the program read. Press it only when you are sure. You can take
> it back in **Settings → Normal**.

## Protect a folder

In **Settings → Guarded folders** press **Add a folder** and choose one with private things. When a program you have not
allowed enters it, Messiah tells you at once. With **Stop the program** on, it also stops it. Messiah puts two hidden bait files in
the folder; leave them there. A program that reads everything meets one of them first and waits until Messiah has decided.

This is an alarm with a brake: a small file may already have been read before the program is stopped. For a folder you open
rarely, tick **Locked**. Then Windows itself lets no ordinary program in. You cannot go in either until you press
**Unlock for…**, and afterwards it locks itself again. A program with administrator rights can still get in.

A locked folder cannot stay locked forever, even if Messiah is gone:

- Removing Messiah unlocks everything first. If a folder cannot be unlocked, Messiah is not removed.
- Without Messiah, open the folder in Explorer and press **Continue**.
- Or run this as administrator: `icacls "D:\My folder" /reset /T`

## Too many notifications?

In **Settings → Notifications** choose one of three:

- **Only what matters**: only red signals pop up.
- **Balanced**: red at once, yellow together at most once an hour.
- **Everything**: every red and yellow signal at once.

This changes only what pops up. Everything is still watched and kept in **Signals**. **Settings → Rules** is different: a rule
that is off is not watched at all.

## The other pages

- **Programs and connections**: what each program sent and touched in the last half hour.
- **AI tools**: what each AI tool read, changed, deleted and sent, for up to a month. If one is missing, press **This is an AI tool** in the panel of the program.
- **Traffic**: how much each program sent and received, for up to 12 months.
- **Load**: which programs and Windows services keep the processor busy, while you work and while you are away (5 minutes
  without mouse and keyboard, and nothing on the full screen). Kept for 31 days.
- **Devices**: what is on your home network and what was plugged in by USB. Use **Rename** to give a device a name you know.
- **Windows**: what starts with the computer, what Windows does on its own, and settings malware likes to change.

## Questions

**Why does Windows ask for permission?** Because you are making the protection weaker, for example turning a rule off. If
you did not do that yourself, refuse.

**Does Messiah replace my antivirus?** No. Keep it on. Messiah watches what programs do; an antivirus looks for known
harmful files.

**Does it send my data anywhere?** No, unless you ask it to. See [Privacy](../README.md#-privacy).

**What can it not see?** Screenshots, key logging, the clipboard and what is inside encrypted traffic. "No signals" does not
mean "surely clean".

**I closed the window. Am I still protected?** Yes. The guard keeps working without the window, but notifications come from the
icon by the clock, so leave the icon on.
