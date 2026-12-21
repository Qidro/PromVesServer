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
        // Разрешение использования камер для создания фотографий.
        public bool UseCameraPhoto { get; set; }

        // Разрешение использования камер для записи видео.
        public bool UseCameraVideo { get; set; }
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
