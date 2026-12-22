# Arquitetura — Milestone 11

```text
ServerMonitor.App  ──→ ServerMonitor.Core
        ├────────────→ ServerMonitor.Infrastructure
        └────────────→ ServerMonitor.Collectors

ServerMonitor.Infrastructure ──→ ServerMonitor.Core
ServerMonitor.Collectors     ──→ ServerMonitor.Core
        └────────────────────→ ServerMonitor.Infrastructure
```

`ServerMonitor.App` contém a composição por dependency injection, a shell WinUI 3, Views, ViewModels, diálogos, serviços estritamente relacionados com apresentação, recursos de localização e design tokens. A UI depende de contratos do Core e não acede diretamente à persistência, ao Credential Manager nem à biblioteca SSH.

`ServerMonitor.Core` contém o modelo `Server`, o snapshot normalizado, validação, estados de conexão, identidades de host, contratos e os workflows de gestão de perfil. `Infrastructure` implementa persistência JSON não sensível, Windows Credential Manager, host-key trust, o adaptador SSH.NET e as portas remotas Linux e macOS de comandos fechados. `Collectors` contém os collectors Linux e macOS, os parsers puros e o `MetricsCollectorRouter`; conhece apenas as portas especializadas da Infrastructure, nunca SSH.NET.

## Decisões do bootstrap

- `.NET 10` e Windows App SDK `2.3.1`;
- aplicação unpackaged x64 no Milestone 1;
- MVVM simples, sem framework MVVM adicional;
- `Microsoft.Extensions.Hosting` para DI e lifecycle;
- `Microsoft.Extensions.Logging.Debug` para logging sem ficheiros ou dados sensíveis;
- recursos RESW externos; `en-US` é o idioma padrão/fallback do pacote (REL.0C); no primeiro arranque o idioma do Windows resolve por língua base (`pt-BR` → pt-BR, outro `pt-*` → pt-PT, resto → en-US) e uma escolha persistida nunca é substituída;
- `DesktopAcrylicBackdrop` para o backdrop da janela, Acrylic interno com tint subtil e fallback opaco/alto contraste;
- shell leve com `Frame`, sem sidebar permanente;
- A página Server Detail (`ServerDetailViewModel`, UI.5) e o `ServerCompactCard` partilham o mesmo `ServerCardViewModel` vivo; o Detail compõe-no e só acrescenta apresentação.

`DesktopAcrylicKind.Thin` foi avaliado através de `DesktopAcrylicController`. Na combinação validada de Windows 11 e Windows App SDK 2.3.1, a ligação direta do controller causou uma falha nativa durante o arranque; por isso a implementação utiliza o `DesktopAcrylicBackdrop` suportado pela shell. `SystemBackdropElement` também não é aplicado a cada card: repetir backdrops de sistema em superfícies adjacentes aumentaria custo e sobreposição de materiais, enquanto o Acrylic interno já fornece a separação necessária.

## Fluxo de configuração e segredos

```text
View / ViewModel
      │
      ▼
IServerProfileService
      │ coordena configuração e referência opaca
      ▼
IServerService ──────────────→ %LOCALAPPDATA%\ServerMonitor\servers.json
      │
      └─ IServerCredentialStore → Windows Credential Manager
```

O ficheiro contém configuração não sensível: identidade lógica, endpoint, utilizador, OS, método de autenticação, caminho da chave privada e uma referência GUID opaca. Passwords, passphrases e conteúdo de chaves nunca são serializados.

## Fluxo SSH seguro

```text
ViewModel → ISshConnectionService → probe sem credencial
                                  ├─ host desconhecido → aprovação explícita
                                  ├─ mismatch → bloqueio
                                  └─ host confiado → autenticação → uname -s
```

`SSH.NET` fica encapsulado em `Infrastructure/SSH`. A primeira ligação não envia a credencial: captura a host key com autenticação `none`, apresenta a fingerprint SHA-256 e só repete a ligação autenticada após confiança explícita. A confiança fica separada em `%LOCALAPPDATA%\ServerMonitor\known-hosts.json`. Estados de conexão são transitórios, tipados e não implicam monitorização periódica.

Detalhes de transporte, política criptográfica e credenciais constam das ADR-006 e ADR-007.

Sondas e leituras registadas (ADR-027) e ações remotas iniciadas pelo utilizador (ADR-035) usam este mesmo caminho: a chave do host tem de estar já confiada, e nenhum deles confia no primeiro uso. Uma ação só corre com um gesto de uso único emitido num clique, nunca a partir do ciclo de monitorização. A build de origem não regista nenhuma ação.

## Pipeline manual de métricas Linux e macOS

```text
ServerDetailPage → ServerDetailViewModel → ServerCardViewModel → IServerMetricsCollector
                                      │
                                      ▼
                            MetricsCollectorRouter
                       (por Server.OperatingSystem;
                        Auto resolvido via uname -s do M3)
                          ┌───────────┴───────────┐
                          ▼                       ▼
                 LinuxMetricsCollector    MacOsMetricsCollector
                          │                       │
                          ▼                       ▼
              ILinuxMetricsRemoteSource   IMacOsMetricsRemoteSource
                          └───────────┬───────────┘
                                      ▼
                  trust probe → autenticação → sessão única
                                      │
                                      ▼
                   catálogo Linux/macOS fixo → raw output
                                      │
                                      ▼
                      parsers puros → ServerMetricsSnapshot
```

O refresh é iniciado apenas pelo utilizador e protegido por single-flight por `ServerId`. Snapshot, estado de refresh e último erro vivem num store transitório em memória; não são escritos em `servers.json`. A UI recebe apenas `IServerMetricsCollector` (o router) e nunca recebe um executor ou texto shell; não conhece as diferenças entre Linux e macOS.

Falhas individuais de parsing mantêm a métrica como `null`, distinguindo unknown de zero. Falhas de trust, autenticação, transporte, timeout ou cancelamento preservam o resultado SSH tipado e não devolvem snapshot. Os catálogos e a estratégia de falha parcial constam das ADR-008 (Linux) e ADR-010 (macOS) e de `docs/metrics.md`.

## Monitorização automática (Milestone 6)

O `MonitoringEngine` (App, `IHostedService`) agenda uma recolha por servidor num loop `async` próprio, com limite global de concorrência, retries só para falhas transitórias e todo o tempo através de um `TimeProvider` injetável. Publica `ServerMonitoringState` (saúde, refresh em curso, stale, timestamps, último erro) no `IServerMonitoringStateStore` transitório. A UI observa esse estado (o card não tem timers) e o refresh manual é encaminhado por `IMonitoringEngine.RefreshNowAsync`, partilhando o single-flight do agendador e reiniciando o intervalo. A saúde usa `ServerHealth` + `MonitoringThresholds`, distinta do estado de conexão SSH. Detalhes de loop, sleep/resume, hidden, logging e política constam da ADR-011.

## Descoberta passiva de rede (Milestone 7)

```text
_ssh._tcp.local. → TmdsMdnsServiceBrowser → IMdnsServiceBrowser
                                                │ Found/Updated/Removed validados
                                                ▼
                                      ServerDiscoveryService
                                  (runtime store + IHostedService)
                                      │                 │
                         ignored-devices.json       Dashboard
                                      │                 │ Adicionar
                                      └────────────┐    ▼
                                               fluxo M3 existente
                                      credenciais → probe → trust → save
                                                               │
                                                               ▼
                                                     M6 via ServersChanged
```

O browser `Tmds.MDns` está encapsulado em `Infrastructure` e observa apenas `_ssh._tcp`. O contrato fakeável `IMdnsServiceBrowser` transporta observações já limitadas e validadas; o `ServerDiscoveryService` agrega anúncios do mesmo service instance entre NICs, preserva IPv4/IPv6, aplica grace/expiry com `TimeProvider` e coalesce notificações materiais. O store runtime é independente dos stores de métricas e monitoring.

Ignorar persiste apenas o hash SHA-256 da identidade provisória DNS-SD em `%LOCALAPPDATA%\ServerMonitor\ignored-devices.json`, separado de `servers.json` e do host-trust. A identidade mDNS serve somente para dedup/UX; após Adicionar, a host-key SSH continua a ser a identidade de confiança. Discovery nunca lê credenciais, inicia SSH, aceita host keys, grava fingerprints ou chama o motor M6. Um servidor guardado é monitorizado apenas pelo reconcile normal de `ServersChanged`.

A descoberta está limitada ao segmento onde multicast é visível; não promete atravessar routers ou VPNs. Linux só aparece se publicar o serviço, por exemplo através de Avahi. Scanning ativo fica deferido para M7.1/futuro. Decisões, limites de input/flood e alternativas Windows constam da ADR-012.

## Shell discreta e alertas locais (Milestone 8)

```text
AppWindow ──minimize──→ TrayService ──→ WinUIExTrayIconAdapter ──→ Shell_NotifyIcon
   ▲                         │
   └──── mesma janela ───────┼── Open / Settings / Exit
                             └── Refresh All → IMonitoringEngine

IServerMonitoringStateStore → ServerAlertCoordinator → IUserNotificationService
              baseline + policy + cooldown             → AppNotificationManager
```

`TrayService` coordena apenas comandos da shell. Existe um único `TrayIcon`, com cleanup explícito e re-registo após `TaskbarCreated` fornecido pelo WinUIEx. Minimizar oculta a janela dos switchers sem recriar a `MainWindow`; Open restaura e ativa essa mesma instância. X/Alt+F4 e Exit seguem o `AppShutdownCoordinator` existente. Em shutdown, o tray é removido na UI thread antes de o host parar, e Discovery, Monitoring, alertas e notifications são drenados na ordem inversa de startup.

`RefreshAllCoordinator` enumera somente servidores configurados — incluindo hidden — e chama `IMonitoringEngine.RefreshNowAsync`. Não executa SSH, não inclui discovery-only e não contorna o limite global nem o single-flight do M6. Chamadas globais simultâneas partilham o mesmo batch e uma falha não cancela os restantes servidores.

`ServerAlertCoordinator` observa o store transitório do M6. A primeira leitura de um servidor (arranque, servidor adicionado de novo, sistema alterado, regresso de `Unknown`) só alerta quando é um problema: Critical alerta logo e Offline alerta na segunda falha consecutiva; Healthy e Warning ficam em silêncio. O último problema avisado por servidor fica em `alert-state.json` (Id, Offline ou Critical, hora) para que o mesmo problema não volte a alertar, nem depois de reiniciar; Healthy ou Warning fecham-no e remover o servidor apaga-o (SVA-16). Estados repetidos e `Unknown` não notificam. Transições para Warning, Critical e Offline, e recuperações para online/Healthy, seguem a policy da ADR-013. Cooldown de cinco minutos é aplicado à mesma categoria por servidor através de `TimeProvider`, sem bloquear escalations para Critical ou Offline. Hidden não significa mute; discovery nunca produz alertas.

`IUserNotificationService` isola a policy da API Windows. A implementação usa `AppNotificationManager`, regista antes de mostrar e remove o registo no shutdown. O build unpackaged/self-contained extrai do package Runtime 2.3.1 o resource DLL de versão idêntica exigido por `Register`; a ausência do payload falha o build, em vez de produzir uma app silenciosamente sem notificações. `IsSupported()`, falhas de registo e o estado do sistema são tratados como capability gates: processo elevado, indisponibilidade, Focus Assist/Do Not Disturb ou policy resultam em no-op/log, não em falha da monitorização. O conteúdo contém apenas título localizado e display name sanitizado — nunca endpoint, credenciais, fingerprint, paths ou erro SSH. Click, quando entregue pelo Windows, restaura a janela existente.

`NotificationsEnabled` é persistido separadamente em `%LOCALAPPDATA%\ServerMonitor\notification-settings.json`, com `true` como default compatível. Desativar continua a avançar o baseline; reativar não reproduz estados passados.

Decisões de dependency, lifetime, semântica de janela, anti-spam e limitações unpackaged constam da ADR-013.

## Modo compacto de widget (Milestone 9)

```text
tray "Modo compacto" / dashboard / Settings / expand
                    │
                    ▼
        IWindowModeCoordinator  ── ModeChanged ──→ MainWindow (troca de apresentação + drag region)
         │ sequência determinística
         ├─ IWindowPlacementAdapter  (AppWindow / OverlappedPresenter / DisplayArea / DPI)
         ├─ WindowPlacementResolver  (clamp/recover: monitor removido, off-screen, DPI, coords negativas)
         └─ IWindowPlacementStore    → %LOCALAPPDATA%\ServerMonitor\window-placement.json

MonitoringEngine → State Store → DashboardViewModel.VisibleServers → ServerCompactCard (mesmo estado)
```

Existe uma única `MainWindow` com duas raízes de apresentação: `StandardRoot` (shell + `DashboardPage`)
e `CompactRoot` (widget com `ServerCompactCard`). O Compact reutiliza `DashboardViewModel.VisibleServers`
e `ServerCardViewModel` — os mesmos ViewModels e o estado ao vivo do M6 —, mostra apenas servidores
configurados visíveis (hidden e discovered-only não aparecem) e nunca duplica processo, janela ou estado.
Métricas desconhecidas continuam a render-se como ausentes, nunca como 0.

O `WindowModeCoordinator` sequencia cada transição Standard ⇄ Compact de forma determinística (captura
bounds do modo que sai → configura presenter → resolve+aplica bounds recuperados → aplica always-on-top →
persiste → anuncia `ModeChanged`). Toda a chamada nativa fica atrás do `IWindowPlacementAdapter` fakeável,
e o `WindowPlacementResolver` puro concentra a recuperação de placement (input não confiável) — o que torna
mode-switching, persistência, multi-monitor e DPI cobertos por testes unitários. Always-on-top é exclusivo
do Compact, via `OverlappedPresenter.IsAlwaysOnTop` (sem polling), e é removido ao voltar a Standard.

O domínio, `IServerService`, persistência e ViewModels de servidor continuam a não conhecer a largura da
janela nem o modo de widget. Um eventual Windows Widget Provider oficial será uma integração separada,
reservada para o M13, conforme a ADR-005 e a ADR-014.

## Observabilidade de workloads read-only (Milestone 11)

```text
MonitoringEngine.ApplyCycleResult (ciclo fresco)
        └────────→ IMonitoringCycleObserver  (= CompositeMonitoringCycleObserver)
                        ├─ HistoryRecorder            (M10 — inalterado)
                        └─ WorkloadCadenceObserver    (M11 — due 60s, non-blocking)
                                 ↓ TryEnqueueScheduled (drop observável)
                          bounded Channel<WorkloadRequest>
                                 ↓  (single consumer)
                   WorkloadCollectorService (IHostedService)
                     · single-flight por servidor · limiter próprio (2)
                     · coalesce Scheduled+Manual  · WorkloadFreshnessMerger
                                 ↓ IWorkloadRemoteSource (catálogo fixo, 1 sessão SSH)
                   docker version/ps · systemctl list-units/list-unit-files · launchctl print system
                                 ↓ parsers puros + WorkloadTextSanitizer
                          ServerWorkloadSnapshot (Docker + Serviços, Availability própria)
                                 ↓
                   IServerWorkloadStore (in-memory, transitório)  ── WorkloadChanged
                                 ↓  (marshal p/ UI thread)
                          Secção Docker/Serviços no detalhe do servidor (só Standard)

IWorkloadRefreshCoordinator.RefreshNowAsync (manual / Refresh All) → WorkloadRequest{Manual} (bypassa throttle, coalesce)
```

O M11 acrescenta uma **segunda fonte read-only** — containers Docker e serviços geridos (systemd/launchd)
— completamente separada do `ServerMetricsSnapshot`. É observabilidade pura: **OBSERVAR, NUNCA
ADMINISTRAR**. O catálogo SSH é **fechado**, em constantes de código
(`Docker/Systemd/LaunchdCommandCatalog`), sem qualquer interpolação de host/user/config/UI e sem nenhuma
API `ExecuteCommandAsync(string)` pública, tal como os catálogos de métricas do M4/M5. Nenhum comando
altera estado; não há sudo. A porta `IWorkloadRemoteSource` (Infrastructure) corre os comandos numa única
sessão autenticada por passagem, e os `Collectors` mapeiam o output cru com parsers puros —
`DockerWorkloadMapper`, `ServiceWorkloadMapper`, `WorkloadManagerPolicy` — sem tocar SSH.NET.

A disponibilidade é **tipada** por servidor e Docker e serviços falham de forma independente
(`DockerAvailability` / `WorkloadServiceAvailability`: `NotInstalled`/`PermissionDenied`/`Unavailable`/
`Available`/`Error`, e `ServiceManager.Unsupported` para OS sem manager suportado). Docker é sondado
**independentemente** do service manager (§69): um Linux sem systemd pode ter Docker. Um `permission
denied` — utilizador SSH fora do grupo `docker`, polkit restrito, ou `launchctl print system` root-only —
vira um estado `PermissionDenied`, **nunca** uma lista falsa nem uma escalada com sudo. Estado e health de
container ficam em campos separados; `docker stats` (CPU/memória por container) fica fora do M11, com os
campos `nullable` reservados.

A cadência integra-se **de forma mínima**: o `CompositeMonitoringCycleObserver` acrescenta o
`WorkloadCadenceObserver` ao lado do `HistoryRecorder`, isolando cada um num `try/catch` — o
`MonitoringEngine` continua a ver um único observador e a engine thread não muda. Não há timer novo: o
observador ride o sinal de ciclo do M6 com uma política pura de "due" a 60 s por servidor, faz um enqueue
não-bloqueante e a recolha SSH corre no `WorkloadCollectorService` fora da engine thread, com limiter
próprio (default 2) e **single-flight por servidor** (padrão `ServerMonitor` do M6; waiter inscrito sob o
lock que limpa o in-flight). Refresh manual e Refresh All forçam e coalescem, ignorando o throttle. Uma
falha de workloads nunca afeta a monitorização de host, e Docker e serviços isolam-se mutuamente.

O store `IServerWorkloadStore` é **in-memory e transitório** (sem SQLite, sem JSON, sem
`%LOCALAPPDATA%`), reconstruído a cada arranque e removido no reconcile de `ServersChanged`. A freshness é
honesta (`WorkloadFreshnessMerger`): numa falha, as listas anteriores ficam *stale*, `CapturedAtUtc` não
recua e `unknown ≠ zero`. O output remoto é tratado como **não confiável**: byte cap de transporte, count
caps (≤ 512 containers / ≤ 2048 serviços) com flag `Truncated`, e `WorkloadTextSanitizer` (clamp a 256
chars, strip de control-chars, sequências ANSI/CSI e overrides bidi/Trojan-Source). O store nunca contém
segredos, credenciais, host keys, username nem erro SSH cru; o logging regista só `ServerId`/estado/
contagem/duração.

Os workloads têm secção própria no detalhe do servidor (apenas Standard Mode) e **não** alteram
`ServerHealth`/`MonitoringThresholds`, **não** geram notificações, **não** entram no histórico do M10 e
**não** aparecem no modo compacto. Ações remotas (restart de serviços/containers, gestão Docker) ficam
explicitamente fora do M11 — são V3 do roadmap. Decisões, catálogo completo, tabelas de mapeamento e
limites constam da ADR-016.

## Ponto de extensão da interface (contribuições do shell)

Um `IFeatureModule` estático pode acrescentar interface ao shell através de `Contributions`
(`ShellContributions`, em `ServerMonitor.Features`). Cada contribuição é um descritor neutro
`ShellContribution { Id, Order, TitleResourceKey, CreateView, IconPathData? }`, de dois tipos: **secções de
Definições** (mostradas na página Definições, depois das secções próprias) e **entradas de navegação** (mostradas na
barra lateral, depois de Histórico e antes de Definições). O membro tem implementação por omissão vazia, por isso os
módulos existentes não mudam; nenhum módulo deste repositório contribui interface hoje.

- **Mesmo gate dos serviços.** `FeatureComposition.Compose` só lê `Contributions` de um módulo que compôs.
  Um módulo incondicional contribui sempre, diga o fornecedor o que disser (mesmo que lance); um módulo
  condicional recusado não contribui nada e nem chega a ser consultado. O fornecedor continua fora do
  contentor.
- **Encaminhamento por `Id`.** O shell cria a vista chamando `CreateView` e navega por id
  (`INavigationService.GoToContribution`, que passa pelo mesmo exit guard das outras navegações), sem tipo genérico
  nem reflexão; as páginas próprias continuam a usar `NavigateTo<TPage>()`.
- **Ordem determinística.** `ShellContributionOrdering.Arrange`: um id repetido ou igual a um id próprio do
  shell é descartado (ganha o primeiro, pela ordem de composição) e registado em log; os restantes ordenam-se
  por `Order` e depois por `Id` (ordinal).
- **O que o shell aceita.** Uma entrada de navegação tem de ser uma `Page` (o shell remonta-a no frame quando o tema
  muda); uma secção de Definições pode ser qualquer `FrameworkElement`. Em ambos os casos, um elemento novo, sem pai.
  Um título sem recurso fica registado em log e mostra um rótulo neutro ("Sem título"), nunca o id. Sem ícone, a
  entrada usa o ícone genérico; um ícone que não seja path markup válido é verificado no host, dentro do isolamento,
  fica no log e é trocado pelo genérico, por isso nunca chega à barra lateral.
- **Falhas nunca fatais.** `ShellContributionHost` cria as vistas uma vez, no thread de UI, dentro de try/catch: uma
  fábrica que lança, ou que devolve algo que o shell não aceita, remove só essa contribuição e fica no log (tipo da
  exceção, nunca a mensagem). Colocar a vista na árvore também passa por try/catch (`TryAttach`), secção a secção, por
  isso uma secção que falhe ao entrar deixa a página Definições construída.
- **Vida das vistas.** Cada vista é criada uma vez e dura o processo inteiro: volta a ser mostrada em cada visita e
  nunca é descartada. Tem de aguentar vários `Loaded`/`Unloaded` (navegação e mudança de tema), libertar o que segura
  em `Unloaded` e não depender de `Dispose`.
- **Sem contribuições, sem mudança.** As sequências de ids da navegação (`overview`, `servers`, `history`,
  `settings`) e das secções de Definições (`appearance`, `monitoring`, `window`) ficam iguais à baseline
  guardada nos testes, que também a confrontam com o XAML.

Só se aceitam módulos estáticos, listados no composition root; não há carregamento dinâmico.

**Contribuições fornecidas pela composição.** Ao lado do gancho de módulos, `App.xaml.cs` declara um segundo gancho
parcial vazio, na mesma forma clássica: sem implementação, o compilador remove a chamada. Recebe três listas novas e
vazias, e só isso (nem contentor, nem catálogo, nem fornecedor, nem navegação), por isso não pode acrescentar
capacidades, funcionalidades nem serviços. Só corre fora dos arranques de QA. As três listas:

- **Secções de Definições** (`ShellContribution`): depois das contribuições dos módulos compostos e pela mesma
  ordenação; em caso de id igual ganha a contribuição composta, e os ids próprios do shell são rejeitados.
- **Páginas não listadas** (`ShellContribution`, vista `Page` sem pai): alcançadas só por id (`GoToContribution`),
  nunca aparecem na barra lateral. Um id já usado por uma entrada de navegação ou por um destino próprio é rejeitado.
- **Ligações** (`ShellLink { Id, Order, TitleResourceKey, TargetId, Placement, Label?, Hint?, IconPathData? }`, sem
  vista): o shell desenha-as com os seus próprios controlos. `SettingsCard` é um cartão na linha de cartões-ligação
  das Definições, entre "Dados e servidores" e "Sobre o ServerAlyzer": três por linha em largo, um por linha abaixo de
  700, pela mesma ordem; sem cartões contribuídos, a linha é a de sempre (dois). O cartão tem ícone 18, rótulo e a dica
  visível a seguir (12 Medium, cor secundária), e é desenhado por um template, por isso segue o tema e o alto
  contraste. `SidebarFooter` é uma entrada no rodapé da barra lateral, logo acima de Definições: em expandido, uma
  pílula de 176×36 (raio 12, preenchimento sólido dos tokens, sem contorno) com uma linha de 12 px "rótulo · dica";
  no rail, o círculo de 46 com o ícone e uma tooltip. Em expandido, a linha completa aparece em tooltip só quando
  está cortada. Está na ordem das setas da barra lateral, entre o último destino
  e Definições, só para foco (Enter/Espaço ativam, nunca fica selecionada). Há no máximo uma (ganha a primeira pela
  ordenação, as outras ficam no log). O nome para o Narrador é o rótulo e o texto de ajuda é a dica. Abrir uma ligação navega por id, pelo exit guard. Uma ligação cujo
  `TargetId` não é uma página que o shell mostra é descartada, com log. O rótulo e a dica dinâmicos são lidos pelo
  shell, dentro de try/catch, quando a ligação é construída, depois de cada navegação, quando a janela volta a ficar
  ativa e depois de mudar o tema. Se o fornecedor lançar ou não devolver nada, aparece o título do recurso e depois
  "Sem título", nunca o id.

Os módulos não podem fornecer páginas não listadas nem ligações: `FeatureComposition` só recolhe as secções e as
entradas de navegação de um módulo composto.

**Contrato das páginas não listadas.** Uma página não listada não navega sozinha. Por cima dela, a janela desenha um
cabeçalho de retorno, "‹ Definições": é um controlo do shell, com teclado, anel de foco e nome para o Narrador, que vai
para Definições pela navegação e pelo exit guard da página. Fica alinhado com o padding da página: 40 em largo, 24
quando o conteúdo tem menos de 700. A navegação entre sub-páginas fica dentro da própria
`Page`. A página é criada uma vez e nunca é descartada, como qualquer vista contribuída.

**Sem nada fornecido, sem mudança.** Sem ligações nem páginas não listadas, não há pílula no rodapé, cartão,
cabeçalho de retorno nem rotas novas. Nenhum destes controlos é criado e a árvore é a do XAML.

**Larguras da barra lateral.** A coluna expandida tem 224 (padding 24 + 24) e todos os itens expandidos têm 176: os
destinos próprios, as entradas contribuídas, a pílula do rodapé e Definições. No rail, os itens são o círculo de 46,
numa coluna de 80; o breakpoint continua nos 1040. O padding do conteúdo das páginas continua a 40.

## Fronteira de rede

`NetworkBoundaryAllowlistTests` lê os metadados compilados de Core, Infrastructure, Collectors, Features, App, o
fornecedor do widget e os dois assemblies de contrato, e compara-os com listas exatas medidas no código:

- **Tipos:** qualquer tipo de `System.Net`, `Windows.Web` ou `Windows.Networking` (e subnamespaces). Hoje só há tipos
  de endereço, de interface e de erro (`IPAddress`, `AddressFamily`, `NetworkInterface`, `SocketError`,
  `SocketException`), nenhum dos quais abre ligações.
- **Assemblies:** nenhuma camada pode referenciar um assembly que faz ligações (`System.Net.Http`, `Sockets`,
  `Requests`, `WebClient`, `WebSockets`, `NameResolution`, `Ping`, `Quic`, `Security`, `Mail`, `HttpListener`,
  `Microsoft.Extensions.Http`, entre outros). Todas as outras referências fora da família `System` estão numa lista por
  camada, por isso um pacote novo passa por revisão. Os pacotes da lista que fazem ligações são os dois caminhos
  existentes: SSH.NET (os servidores do utilizador) e Tmds.MDns (descoberta na rede local). Um assembly do produto
  referenciado por uma camada tem de ser ele próprio uma camada lida.
- **Módulos nativos:** cada biblioteca importada com `DllImport`/`LibraryImport`.
- **O que as frameworks de UI vão buscar sozinhas:** `WebView2` e o namespace `Microsoft.Web.WebView2`; todas as
  fontes de imagem (`ImageSource` e o namespace `Microsoft.UI.Xaml.Media.Imaging`, por isso uma string convertida em
  imagem, por `XamlBindingHelper.ConvertValue` ou por um `x:Bind` de uma string a um `Source`, também é vista); os
  namespaces `Windows.Media.Streaming` e `Windows.Services.Store`; e, por padrão de nome, qualquer membro de um tipo
  `Windows.*`/`Microsoft.*` com `FromUri` no nome (`MediaSource.CreateFromUri`, `XmlDocument.LoadFromUriAsync`,
  `StorageFile.CreateStreamedFileFromUriAsync`, `RandomAccessStreamReference.CreateFromUri`, …). Hoje só aparece
  `RenderTargetBitmap`, na autoverificação de QA, que desenha um elemento local e não abre URI.
  `Windows.System.Launcher` está na lista onde é usado: entrega o endereço ao browser do utilizador (ou ao protocolo da
  própria app) e a app não faz ligação nenhuma.
- **Fontes de imagem e media na XAML da App:** a XAML compila para binário e não para IL, por isso os elementos que
  carregam um URI (`Image`, `ImageBrush`, `BitmapIcon`, `ImageIcon`, `PersonPicture`, `MediaPlayerElement`, `WebView2`,
  `BitmapImage`, `SvgImageSource`) com a fonte ligada (`x:Bind`, `Binding`, `TemplateBinding`) estão numa lista, tal
  como qualquer `BitmapImage`, `SvgImageSource` ou `WebView2` declarado. Hoje as duas listas estão vazias.
- **Endereços escritos no produto:** cada literal `http://`/`https://` no código compilado das camadas e na XAML da
  App, numa lista exata com o seu destino. Hoje há um: a página do projeto, aberta no browser a partir de Acerca de.
  Identificadores de namespace XML não são endereços e ficam de fora. Não são vistos os endereços construídos em
  runtime (ficheiros de recursos, dados do utilizador); esses só chegam à rede pelos tipos e membros acima.
- **Limites documentados:** um tipo resolvido por nome em runtime (proibido pela guarda R6c); um membro de framework
  que carrega um URI sem `FromUri` no nome e fora da lista; e um URI dado a um elemento por um setter genérico
  (`SetValue` com uma propriedade encontrada em runtime) ou por um estilo, que não nomeia nenhum tipo vigiado.

Um novo caminho de rede é uma decisão de produto que altera estas listas em revisão.
