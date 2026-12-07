using System;
using System.Collections.Generic;
using System.Text;

namespace PromVesServer.Models
{
    //модель для хранения данных главного конфига
    public class GeneralConfiguratorModel
    {
        //название протокола
        public string Protocol { get; set; } = "";
        //название табла
        public string Board { get; set; } = "";
        //разрешение использования камер
        public bool UseCamera { get; set; }
        //режим динамического отображения состояния
        public bool StateDynamic { get; set; }

        //распознавание состояния
        public bool Recognition { get; set; }
    }
    public class GeneralConfiguratorRoot
    {
        public GeneralConfiguratorModel GeneralConfigurator { get; set; }
    }
}
