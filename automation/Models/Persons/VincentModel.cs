using System.Reactive.Disposables;
using Automation.Configuration;
using Microsoft.Extensions.Options;

namespace Automation.Models.Persons;

public sealed class VincentModel : IPerson, IDisposable
{
    private readonly IDisposable _subscriptions;

    public bool IsSleeping { get; set; }
    public bool IsDriving { get; set; }
    public bool IsHome { get; set; }
    public string? DirectionOfTravel { get; set; }
    public string? State { get; set; }

    /// <summary>Vincent's WhatsApp "lid" identifier, from <c>config.json</c> (<see cref="Automation.Configuration.WhatsAppConfig"/>).</summary>
    public string Whatsapp { get; }

    public VincentModel(IEntities entities, IOptions<AppConfig> config)
    {
        Whatsapp = config.Value.Whatsapp.Vincent;
        IsSleeping = entities.InputBoolean.Sleepingvincent.IsOn();
        IsDriving = entities.BinarySensor.VincentPhoneAndroidAuto.IsOn();
        IsHome = entities.InputBoolean.Awayvincent.IsOff();
        State = entities.Person.VincentMaarschalkerweerd.State;
        
        _subscriptions = new CompositeDisposable(
            entities.InputBoolean.Sleepingvincent.StateChanges().Subscribe(x => IsSleeping = x.New.IsOn()),
            entities.BinarySensor.VincentPhoneAndroidAuto.StateChanges().Subscribe(x => IsDriving = x.New.IsOn()),
            entities.InputBoolean.Awayvincent.StateChanges().Subscribe(x => IsHome = x.New.IsOff()),
            entities.Sensor.DistanceVincentDirectionOfTravel.StateChanges().Subscribe(x =>
            {
                if (x.New?.State != null) DirectionOfTravel = x.New.State;
            }),
            entities.Person.VincentMaarschalkerweerd.StateChanges().Subscribe(x => State = x.New?.State)
        );
    }


    public void Dispose()
    {
        _subscriptions.Dispose();
    }
}