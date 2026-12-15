# Security

Messiah runs as a Windows service with high rights, so a weakness in it matters. Please do not report one in a
public issue.

## Reporting

Use GitHub's private reporting: the **Security** tab of this repository → **Report a vulnerability**. Describe what
you found, the Windows version and the Messiah version, and the steps to reproduce it.

You will get an answer as soon as possible. Once a fix is out, you will be credited if you wish.

## Scope

In scope: the guard service (`core/`), the window (`app/`), the pipe between them, the installer, the advisor and the
MCP server. For example: a way for an ordinary program to change the guard's settings, to talk to the guard as if it
were the window, to stop or blind the guard without a signal, or to make the advisor send data you did not approve.

Out of scope: a threat that Messiah does not notice. That is a missed detection; please open a normal issue for it.

## Official source

The only official source of Messiah is this repository. Copies elsewhere are not checked by us.
