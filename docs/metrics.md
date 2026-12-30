# Métricas Linux e macOS — Milestones 4 e 5

O M4 implementa recolha exclusivamente manual para servidores configurados como Linux; o M5 acrescenta macOS reutilizando o mesmo pipeline. Não existe polling, armazenamento histórico, gráficos ou execução remota fornecida pelo utilizador. Linux e macOS são apenas collectors diferentes a alimentar o mesmo `ServerMetricsSnapshot`; um `MetricsCollectorRouter` seleciona o collector por `Server.OperatingSystem` (resolvendo `Auto` via a deteção de host do M3) e é o único `IServerMetricsCollector` que a UI e o store consomem. Ver a secção macOS mais abaixo e a ADR-010.

## Pipeline

```text
ServerDetailPage (UI.5)
  → IServerMetricsCollector
  → LinuxMetricsCollector
  → ILinuxMetricsRemoteSource
  → sessão SSH autenticada e validada do M3
  → catálogo fixo de comandos Linux
  → parsers puros
  → ServerMetricsSnapshot
```

`ServerMetricsSnapshot` é um modelo normalizado do Core. Memória e disco usam bytes (`long?`), percentagens usam `double?`, uptime usa `TimeSpan?` e o instante de recolha usa `DateTimeOffset`. `null` significa desconhecido; zero é um valor real e nunca é usado para mascarar falhas.

## Fontes controladas

| Dado | Comando fixo | Regra principal |
| --- | --- | --- |
| CPU | `cat /proc/stat` duas vezes | deltas entre total e `idle + iowait`, com intervalo local assíncrono de 500 ms |
| Memória | `cat /proc/meminfo` | `MemTotal - MemAvailable`, kB do kernel convertidos para bytes |
| Disco raiz | `LC_ALL=C df -P -B1 /` | apenas `/`, saída POSIX em bytes |
| Uptime | `cat /proc/uptime` | primeiro valor, parsing invariant |
| Hostname | `cat /proc/sys/kernel/hostname` | texto simples, limitado e sem decoração de shell |
| Sistema | `cat /etc/os-release` | allowlist de `NAME`, `VERSION`, `VERSION_ID` e `PRETTY_NAME`; nunca `source`/`eval` |
| Load average | `cat /proc/loadavg` | os três primeiros campos (1, 5 e 15 min), parsing invariant, ≥ 0 e finitos; qualquer campo inválido torna a leitura `null`. O número de CPUs lógicas vem das linhas `cpuN` do `/proc/stat` já lido (M16.1, load average) |
| Lista de discos (SVA-71) | `LC_ALL=C timeout 3 df -P -B1 -l -T -t ext2 … -t fuseblk` | último comando da recolha; só tipos locais da lista; ver "Lista de discos" abaixo |

Nenhuma string de configuração, host, username ou UI é concatenada nestes comandos. A aplicação não publica uma API genérica `ExecuteCommandAsync(string)`.

## Falhas parciais

Um comando com exit status não-zero, output individual malformado ou campo opcional ausente torna apenas essa métrica indisponível. Grupos coerentes, como memória e disco, ficam integralmente `null` quando não podem ser validados. Um snapshot parcial é válido se contiver pelo menos um dado real.

Falhas de trust, autenticação, transporte, timeout ou cancelamento encerram a recolha e mantêm o erro SSH tipado do M3. Se a sessão funcionar mas nenhuma fonte produzir dados utilizáveis, o resultado é `NoMetricsAvailable` e não um snapshot de zeros.

## Limites e segurança

- uma recolha usa uma única sessão SSH autenticada depois do probe de host key;
- credenciais só são lidas depois de a fingerprint apresentada coincidir com a confiança persistida;
- o deadline cobre probe, autenticação, comandos e intervalo entre amostras;
- stdout é drenado concorrentemente com stderr e limitado por fonte; output excessivo fica indisponível;
- parsers aplicam limites adicionais de tamanho/linhas, parsing invariant e aritmética checked;
- outputs, stderr, segredos e paths de private key nunca são registados;
- o estado de métricas é transitório e não é persistido em `servers.json`.

## Apresentação

A página Server Detail (UI.5) mostra apenas valores disponíveis de CPU, RAM, disco, uptime e sistema operativo (e, desde M16.1, o load average com o número de CPUs no cartão de CPU, só quando o host os reporta), com refresh manual e "Última atualização"; um valor desconhecido é "—", nunca 0. Antes da primeira recolha apresenta "A recolher métricas…". Durante a recolha o comando fica indisponível e um estado discreto é anunciado por acessibilidade. O último snapshot válido é preservado se uma atualização posterior falhar. A apresentação é idêntica para Linux e macOS: o card é agnóstico do OS de origem.

## macOS — Milestone 5

O macOS usa a userland BSD (sem GNU coreutils) e não expõe um contador cumulativo de ticks de CPU por CLI base equivalente a `/proc/stat`. O `MacOsMetricsCollector` encapsula estas diferenças e produz o mesmo `ServerMetricsSnapshot`.

| Dado | Comando fixo | Regra principal |
| --- | --- | --- |
| CPU | `top -l 2 -n 0` | duas amostras auto-geradas por `top` (~1s); última linha `CPU usage:`, `user + sys`; sem `sleep` remoto |
| Memória | `vm_stat` + `sysctl -n hw.memsize` | `used = (active + wired down + compressor) * pageSize`; total = `hw.memsize`; inactive/speculative/purgeable contam como disponíveis |
| Disco raiz | `df -P -k /` | apenas `/`; BSD df sem `-B`; blocos de 1024 bytes convertidos para bytes; `used = 1024-blocks − Available` e `percent = used / 1024-blocks × 100` (contentor APFS); Used e Capacity só são validados (desde SVA-72) |
| Uptime | `sysctl -n kern.boottime` | apenas o campo `sec` (epoch UTC); uptime derivado pelo `TimeProvider`, descartado se negativo |
| Hostname | `hostname` | parser partilhado e agnóstico de OS |
| Sistema | `sw_vers` | allowlist de `ProductName`, `ProductVersion`, `BuildVersion` |
| Lista de discos (SVA-71) | `df -P -k -l` + `mount` | últimos comandos da recolha, sob um só limite; ver "Lista de discos" abaixo |
| Load average | `sysctl -n vm.loadavg hw.logicalcpu` | duas linhas no mesmo exec: `{ a b c }` e o número de CPUs lógicas; cada linha é lida sozinha, uma inválida ou em falta fica `null` e não esconde a outra; se o próprio `sysctl` falhar (saída ≠ 0) as duas ficam `null` (M16.1, load average) |

Disco no APFS (SVA-72, 2026-12-23): em APFS, `/` é o volume de sistema selado. Na mesma linha do `df`, as colunas Used e Capacity referem-se só a esse volume, enquanto 1024-blocks e Available são do contentor inteiro, partilhado por todos os volumes. Ler Used e Capacity mostrava, por exemplo, 7% num Mac cujo contentor estava 60,2% cheio. O valor passa a ser `used = total − available` e `percent = used / total × 100`, com o mesmo comando. A linha continua a ser rejeitada (disco desconhecido) se o volume não for exatamente `/`, se o total não for positivo, se Used ou Available não forem números ≥ 0 e ≤ total, ou se Capacity não for um `N%` entre 0 e 100. Num sistema de ficheiros sem contentor, onde `used + available = total`, o valor é o mesmo de antes.

O tamanho da página é lido do cabeçalho do `vm_stat` e nunca assumido como 4096 (Apple Silicon usa 16384). As regras de falha parcial, segurança, limites e não-persistência são as mesmas do Linux. O catálogo e as decisões constam da ADR-010.

## Lista de discos (SVA-71, PR 1)

Além do disco raiz, a recolha lê todos os discos locais do servidor para `ServerMetricsSnapshot.Disks`. Os três campos de disco existentes (`DiskUsedBytes`, `DiskTotalBytes`, `DiskUsagePercent`) continuam a vir do comando de `/` de sempre, sem mudança; quem os mostra ou avalia lê a lista por `DiskReadings.Effective` (ver "Estado dos discos").

- **Limite próprio.** Um mount de rede morto pode prender o `df`. A lista corre no fim da recolha com um limite nosso de 4 s, cortado para acabar 0,5 s antes do prazo da operação (e saltada se sobrar menos de 0,25 s). No Linux, `timeout 3` pára o `df` do lado remoto antes disso. No macOS, o mesmo limite cobre `df` e `mount` juntos. Se o limite disparar, só a lista fica `null`: CPU, memória, `/` e o resto do snapshot são publicados. Um cancelamento pelo chamador continua a cancelar a recolha inteira. Parar o comando fecha só o seu canal; a sessão continua aberta para as probes da fase 2.
- **Saída parcial.** O `df` sai com 1 quando um disco não se lê, mas imprime os outros: só para este comando, exit 0 ou 1 é aceite e as linhas válidas contam. Qualquer outro exit (por exemplo 124 do `timeout`) torna a lista `null`. Nenhum outro comando aceita exit ≠ 0. O `mount` precisa de exit 0.
- **O que conta (Linux).** Tipos locais pedidos ao `df` (ext2/3/4, xfs, btrfs, zfs, f2fs, bcachefs, jfs, vfat, exfat, ntfs3, fuseblk) e de novo verificados no parser. Ficam de fora fontes `/dev/loop*`, `/boot`, `/boot/efi` e `/efi`, tmpfs, overlay, squashfs e discos de rede. Linhas com a mesma fonte (bind mounts, subvolumes btrfs) contam uma vez, em `/` se lá estiver, senão no caminho mais curto. A percentagem é a coluna Capacity do `df`.
- **ZFS.** Datasets agrupados por pool só com o `df`, sem `zpool`: usado = soma do usado dos datasets; total = esse usado + o espaço livre do pool contado uma vez; percentagem arredondada para cima. Snapshots e zvols não entram no usado de nenhum dataset, por isso um pool pode ler um pouco abaixo do real.
- **O que conta (macOS).** Só linhas `/dev/diskN…` com linha correspondente no `mount` (sem ela, read-only é desconhecido). Volumes APFS agrupam-se por contentor (`diskN`) e contam uma vez (regra do SVA-72); outros tipos são cada um o seu disco. Um contentor conta se tiver `/` ou um volume com escrita fora de `/System/Volumes/` e de `/Volumes/Recovery`: imagens só de leitura (runtimes de simuladores, instaladores) ficam de fora, mesmo a 98%. Valores: `used = total − available`, como no disco raiz.
- **Texto remoto.** O caminho de montagem é texto do servidor: perde caracteres de controlo, de formatação (bidi) e separadores; acima de 256 caracteres é encurtado no início (`…` + o fim) e a linha mantém-se. Espaços no caminho são preservados.
- **Forma final.** Se faltar `/` numa lista válida, a recolha acrescenta-o a partir da leitura separada de `/`. Assim, um pool ZFS de sistema conserva a soma dos datasets na lista. Acima de 32 discos ficam `/` e os mais cheios. Ordem: disco de sistema primeiro, depois por caminho. Sem lista ou sem nenhuma linha válida, `Disks` é `null`, nunca uma lista vazia.

## Estado dos discos (SVA-71, PR 2)

A saúde, os alertas, o histórico, o widget e todos os ecrãs leem o disco mais cheio, por um só acesso: `DiskReadings.Effective`. Sem lista, leem `/`.

- **Estado da lista.** Cada snapshot traz `DiskListStatus`: `Complete` só com exit 0, todas as linhas lidas e nada cortado acima de 32; `Partial` com exit 1 do `df`, uma linha ilegível ou um corte; `TimedOut` (o nosso limite ou exit 124); `Failed` (outro exit, `mount` falhou, nenhuma linha útil, outro erro SSH); `Skipped` (pouco tempo); `Paused`; `NotRead` (recolha sem lista).
- **Pausa.** Depois de um `TimedOut`, a lista desse servidor (id, host e porta) não corre durante 10 minutos, só em memória. Uma lista `Complete` ou `Partial` limpa a pausa; `Skipped` e `Failed` não pausam.
- **Outros erros SSH na lista.** Se a sessão continua ligada, perde-se só a lista (`Failed`) e o resto do snapshot é publicado. Se a ligação caiu, a recolha falha como antes.
- **Ficheiros do contentor.** `/etc/hosts`, `/etc/hostname` e `/etc/resolv.conf`, que um runtime de contentores monta dentro do contentor, não são discos.
- **Estado efetivo.** O `ServerMetricsStore` constrói, uma vez por recolha bem-sucedida, a lista que todos leem: `/` é sempre a leitura desta recolha; uma lista `Complete` remove já um disco que falte; qualquer outra mantém-no (`IsHeld`) no máximo 1 hora após a sua última leitura, e depois remove-o. Um servidor que nunca deu lista fica com `Disks = null`, como hoje. O estado não é persistido e recomeça com outro host ou porta, ou quando o servidor é removido.
- **Ecrãs.** Com dois ou mais discos, o cartão Disco diz «O mais cheio de N» e o nome do disco, e a página do servidor lista todos na secção «Discos»: o disco de sistema primeiro, os outros por caminho. O nome é a última pasta do caminho; no cartão e na Visão geral é o caminho inteiro se outro disco acabar na mesma pasta. Um disco mantido de uma recolha anterior aparece e conta como os outros. Nomes e caminhos ficam só no ecrã: nunca vão para o ficheiro do widget nem para o histórico.
- **Histórico.** Uma hora fica sem valor de disco só quando esse disco é um mantido de uma recolha anterior. Um servidor com um só disco nunca fica com buracos.
- **Recuperação silenciosa.** Quando um disco sai do estado e o servidor volta a Saudável, o "voltou ao normal" é suprimido só se a saúde, recalculada com os últimos valores dos discos removidos, ainda não fosse Saudável. Um alerta de problema nunca é suprimido.

## Workloads read-only — pipeline separado (Milestone 11)

O M11 (Docker + serviços systemd/launchd read-only) **não** faz parte deste pipeline de métricas de host. É uma **segunda fonte** completamente separada: produz um `ServerWorkloadSnapshot` próprio (nunca infla o `ServerMetricsSnapshot`), com o seu próprio catálogo fixo, cadência e store in-memory. Reutiliza os mesmos princípios — catálogo fechado sem interpolação, sem `ExecuteCommandAsync(string)`, uma sessão SSH autenticada por passagem, output não confiável com limites de tamanho/linhas, decode UTF-8 estrito, `unknown ≠ zero` e não-persistência — mas acrescenta sanitização de control-chars/ANSI/bidi porque os campos são texto influenciável pelo lado remoto. Ver a secção "Observabilidade de workloads read-only" em [architecture.md](architecture.md) e a ADR-016.
