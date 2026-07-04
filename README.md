# AudioSwitcher

App de bandeja (system tray) do Windows 11 pra **trocar rápido a saída de som
padrão** entre dois dispositivos — por exemplo a caixinha (Realtek) e o headset
(Logitech PRO X) — com um atalho global.

- **Ctrl+Alt+S** alterna entre os dois dispositivos do par.
- **Clique** no ícone da bandeja também alterna.
- **Clique direito** escolhe qualquer dispositivo e configura o par de troca.
- Opção de **iniciar junto com o Windows**.

Troca as três funções (console, multimídia e comunicação) de uma vez, via a
API Core Audio do Windows (`IPolicyConfig.SetDefaultEndpoint`).

## Instalar

Baixe o instalador mais recente na página de
[**Releases**](../../releases/latest) e rode `AudioSwitcher-Setup-x.y.z.exe`.

É uma instalação **por usuário** (não pede UAC/admin): vai pra
`%LocalAppData%\Programs\AudioSwitcher`. Pra remover, use
*Adicionar ou remover programas* ou o atalho *Desinstalar o AudioSwitcher*.

## Dica: Discord no fone e música na caixinha

Deixe a caixinha como padrão e, no Discord em **Voz e Vídeo**, escolha o headset
como saída. Ou use **Configurações do Windows → Som → Volume do aplicativo e
preferências de dispositivo** pra direcionar só o Discord ao fone, sem mexer no
resto do sistema.

## Build (sem SDK — compilador in-box do .NET Framework)

Fonte única em C# 5 (`AudioSwitcher.cs`). Rodar no PowerShell/cmd (não Git Bash):

```powershell
# 1) ícone (gera AudioSwitcher.ico)
csc.exe /target:exe /out:installer\GenIcon.exe /reference:System.Drawing.dll installer\GenIcon.cs
installer\GenIcon.exe

# 2) app (embute o ícone)
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe ^
  /out:AudioSwitcher.exe /win32icon:AudioSwitcher.ico ^
  /reference:System.dll /reference:System.Drawing.dll ^
  /reference:System.Windows.Forms.dll /reference:System.Core.dll AudioSwitcher.cs

# 3) instalador (precisa do Inno Setup 6 — winget install JRSoftware.InnoSetup)
ISCC.exe installer\AudioSwitcher.iss
# saída: dist\AudioSwitcher-Setup-1.0.0.exe
```

> C# 5 **estrito**: sem interpolação de string, sem `?.`/`??`, sem `nameof`,
> sem membros `=>`, sem tuplas. O compilador legado do .NET Framework é o alvo.

## Licença

MIT — veja [LICENSE](LICENSE).
