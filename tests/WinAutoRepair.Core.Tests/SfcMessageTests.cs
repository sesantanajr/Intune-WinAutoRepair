using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WinAutoRepair.Core;
using Xunit;

namespace WinAutoRepair.Core.Tests
{
    /// <summary>
    /// sfc.exe prints its result in the display language of the device, so the result is recognized by message number. The
    /// texts are the ones of sfc.exe.mui (Windows 11 25H2, typos included).
    /// </summary>
    public class SfcMessageTests
    {
        private const string PtRepaired =
            "\r\nA Proteção de Recursos do Windows encontrou arquivos corrompidos e os reparou com êxito.\r\nPara reparos online, os detalhes são incluídos no arquivo de log CBS localizado em\r\n%windir%\\Logs\\CBS\\CBS.log. Por exemplo, C:\\Windows\\Logs\\CBS\\CBS.log.\r\n";

        private static readonly SfcMessageCatalog Portuguese = SfcMessageCatalog.FromMessages(new Dictionary<uint, string>
        {
            [0x40001000] = "\r\nIniciando verificação de arquivos. O processo levará alguns minutos para ser concluído.\r\n",
            [0x40001002] = "\r\nAs alteraçõesdo reparo dos arquivos do sistema entrará em vigor após a próxima reinicialização.\r\n",
            [0x40001003] = "\r\nO número máximo de arquivos entraram na fila para reparo. É necessário\r\nreinicializar o computador para concluir o reparo destes arquivos. Para reparar\r\nos arquivos corrompidos restantes, execute sfc novamente após a reinicialização\r\ndo sistema.\r\n",
            [0x40001004] = "\r\nO número máximo de arquivos foi reparado.\r\nPara reparar os arquivos corrompidos restantes, execute sfc novamente.\r\n",
            [0x40001005] = "\r\nVocê precisa ser um administrador executando uma sessão do console\r\npara poder usar o utilitário sfc.\r\n",
            [0x40001007] = "\r\nA Proteção de Recursos do Windows não pode executar a operção solicitada.\r\n",
            [0x40001008] = PtRepaired,
            [0x40001009] = "\r\nA Proteção de Recursos do Windows encontrou arquivos corrompidos, mas não conseguiu corrigir alguns deles.\r\nPara reparos online, os detalhes são incluídos no arquivo de log CBS localizado em\r\n%windir%\\Logs\\CBS\\CBS.log.\r\n",
            [0x4000100A] = "\r\nA Proteção de Recursos do Windows não encontrou nenhuma violação de integridade.\r\n",
            [0x4000100B] = " \r\nA Proteção de Recursos do Windows encontrou violações de integridade.\r\nPara reparos online, os detalhes são incluídos no arquivo de log CBS localizado em\r\n%windir%\\Logs\\CBS\\CBS.log.\r\n",
            [0x4000100D] = "\r\nHá um reparo de sistema pendente; é preciso reinicializar o computador para concluir a operação.  Reinicie o \r\nWindows e execute novamente o sfc.\r\n",
            [0x4000100E] = "\r\nA Proteção de Recursos do Windows não pôde iniciar o serviço de reparo.\r\n",
            [0x40001012] = "Verificação %1!u!%% concluída.",
            [0x40001013] = "Há outro serviço ou operação de reparo em execução atualmente.  \r\nAguarde o término desse serviço e execute novamente o sfc.\r\n",
            [0x40001015] = "A Proteção de Recursos do Windows não encontrou violações de integridade, mas não pode\r\ngarantir a integridade do sistema porque os metadados do componente estão corrompidos.\r\nExecute \"dism [/Online | /Image] /cleanup-image /restorehealth\" e tente novamente.\r\n"
        });

        private static string Classify(SfcMessageCatalog messages, params string[] console)
            => SfcClassifier.Classify(new[] { "Iniciando verificação de arquivos. O processo levará alguns minutos para ser concluído." }.Concat(console).ToArray(), new string[0], messages);

        [Theory]
        [InlineData("Failed", "A Proteção de Recursos do Windows não pode executar a operção solicitada.")]
        [InlineData("Failed", "Você precisa ser um administrador executando uma sessão do console", "para poder usar o utilitário sfc.")]
        [InlineData("Failed", "A Proteção de Recursos do Windows não pôde iniciar o serviço de reparo.")]
        [InlineData("Repaired", "A Proteção de Recursos do Windows encontrou arquivos corrompidos e os reparou com êxito.", "Para reparos online, os detalhes são incluídos no arquivo de log CBS localizado em", @"C:\Windows\Logs\CBS\CBS.log.")]
        [InlineData("Unrepaired", "A Proteção de Recursos do Windows encontrou arquivos corrompidos, mas não conseguiu corrigir alguns deles.", "Para reparos online, os detalhes são incluídos no arquivo de log CBS localizado em")]
        [InlineData("Unrepaired", "O número máximo de arquivos foi reparado.", "Para reparar os arquivos corrompidos restantes, execute sfc novamente.")]
        [InlineData("NoViolations", "A Proteção de Recursos do Windows não encontrou nenhuma violação de integridade.")]
        [InlineData("CorruptionFound", "A Proteção de Recursos do Windows encontrou violações de integridade.", "Para reparos online, os detalhes são incluídos no arquivo de log CBS localizado em")]
        [InlineData("PendingReboot", "Há um reparo de sistema pendente; é preciso reinicializar o computador para concluir a operação.  Reinicie o", "Windows e execute novamente o sfc.")]
        [InlineData("PendingReboot", "O número máximo de arquivos entraram na fila para reparo. É necessário", "reinicializar o computador para concluir o reparo destes arquivos. Para reparar", "os arquivos corrompidos restantes, execute sfc novamente após a reinicialização", "do sistema.")]
        [InlineData("Busy", "Há outro serviço ou operação de reparo em execução atualmente.", "Aguarde o término desse serviço e execute novamente o sfc.")]
        [InlineData("StoreCorrupt", "A Proteção de Recursos do Windows não encontrou violações de integridade, mas não pode", "garantir a integridade do sistema porque os metadados do componente estão corrompidos.", "Execute \"dism [/Online | /Image] /cleanup-image /restorehealth\" e tente novamente.")]
        public void Every_Result_Is_Recognized_In_The_Language_Of_The_Device(string expected, params string[] console)
            => Assert.Equal(expected, Classify(Portuguese, console));

        [Fact]
        public void The_Printed_Result_Wins_Over_The_Log_Lines_Of_The_Scan()
        {
            // CBS.log lists a file that a later transaction of the same scan repaired
            Assert.Equal("Repaired", SfcClassifier.Classify(
                new[] { "A Proteção de Recursos do Windows encontrou arquivos corrompidos e os reparou com êxito.", "Para reparos online, os detalhes são incluídos no arquivo de log CBS localizado em" },
                new[] { "CSI 0000033b [SR] Cannot repair member file [l:8]'tree.com' of Microsoft-Windows-Tree" }, Portuguese));
        }

        [Fact]
        public void An_Unknown_Language_Never_Reports_A_Clean_Result()
        {
            // 'Verify complete' is written for every batch of a scan, also when it found violations
            string[] sr = { "CSI 00000008 [SR] Verifying 100 components", "CSI 0000000a [SR] Verify complete" };
            Assert.Equal("Unknown", SfcClassifier.Classify(new[] { "Der Windows-Ressourcenschutz hat Integritätsverletzungen gefunden." }, sr, SfcMessageCatalog.Empty));
        }

        [Fact]
        public void A_Repair_That_Needs_A_Restart_Is_Reported()
        {
            string repaired = "A Proteção de Recursos do Windows encontrou arquivos corrompidos e os reparou com êxito.";
            Assert.True(Portuguese.SaysRestartIsNeeded(new[] { repaired, "As alteraçõesdo reparo dos arquivos do sistema entrará em vigor após a próxima reinicialização." }));
            Assert.False(Portuguese.SaysRestartIsNeeded(new[] { repaired }));
        }

        [Fact]
        public void English_Results_Are_Recognized_Without_A_Catalog()
        {
            string Without(string text) => SfcClassifier.Classify(new[] { text }, new string[0], SfcMessageCatalog.Empty);
            Assert.Equal("NoViolations", Without("Windows Resource Protection did not find any integrity violations."));
            Assert.Equal("StoreCorrupt", Without("Windows Resource Protection did not find any integrity violations but cannot guarantee the system integrity because component metadata is corrupted."));
            Assert.Equal("Busy", Without("There is another servicing or repair operation currently running."));
            Assert.Equal("PendingReboot", Without("There is a system repair pending which requires reboot to complete."));
            Assert.Equal("Failed", Without("Windows Resource Protection could not start the repair service."));
        }

        [WindowsFact]
        public void The_Messages_Of_This_Device_Are_Read_From_Its_Language_Files()
        {
            var clean = new Dictionary<string, string>
            {
                ["en-US"] = "Windows Resource Protection did not find any integrity violations.",
                ["pt-BR"] = "A Proteção de Recursos do Windows não encontrou nenhuma violação de integridade."
            };
            string system32 = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot"), "System32");
            string[] installed = clean.Keys.Where(l => File.Exists(Path.Combine(system32, l, "sfc.exe.mui"))).ToArray();
            SfcMessageCatalog catalog = SfcMessageCatalog.LoadInstalled();
            foreach (string language in installed)
                Assert.Equal("NoViolations", catalog.Find(new[] { clean[language] }));
        }
    }
}
