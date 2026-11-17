using System;
using System.ComponentModel;
using MirDB;

namespace Server.DBModels
{
    public enum BotProvisionState { Provisioning = 0, Ready = 1, NeedsReview = 2 }
    // Only stable identity and provisioning receipts persist. Runtime leases never belong here.
    [UserObject]
    [Browsable(false)]
    public sealed class BotCharacterInfo : DBObject
    {
        [Association("BotBindings")]
        public CharacterInfo Character
        {
            get { return _Character; }
            set { if (_Character == value) return; var old = _Character; _Character = value; OnChanged(old, value, "Character"); }
        }
        private CharacterInfo _Character;
        public string ServiceId
        {
            get { return _ServiceId; }
            set { if (_ServiceId == value) return; var old = _ServiceId; _ServiceId = value; OnChanged(old, value, "ServiceId"); }
        }
        private string _ServiceId;
        public string Capabilities
        {
            get { return _Capabilities; }
            set { if (_Capabilities == value) return; var old = _Capabilities; _Capabilities = value; OnChanged(old, value, "Capabilities"); }
        }
        private string _Capabilities;
        public string InstanceKey
        {
            get { return _InstanceKey; }
            set { if (_InstanceKey == value) return; var old = _InstanceKey; _InstanceKey = value; OnChanged(old, value, "InstanceKey"); }
        }
        private string _InstanceKey;
        public string ProfileKey
        {
            get { return _ProfileKey; }
            set { if (_ProfileKey == value) return; var old = _ProfileKey; _ProfileKey = value; OnChanged(old, value, "ProfileKey"); }
        }
        private string _ProfileKey;
        public string PlanKey
        {
            get { return _PlanKey; }
            set { if (_PlanKey == value) return; var old = _PlanKey; _PlanKey = value; OnChanged(old, value, "PlanKey"); }
        }
        private string _PlanKey;
        public bool Enabled
        {
            get { return _Enabled; }
            set { if (_Enabled == value) return; var old = _Enabled; _Enabled = value; OnChanged(old, value, "Enabled"); }
        }
        private bool _Enabled;
        public bool Paused
        {
            get { return _Paused; }
            set { if (_Paused == value) return; var old = _Paused; _Paused = value; OnChanged(old, value, "Paused"); }
        }
        private bool _Paused;
        public BotProvisionState ProvisionState
        {
            get { return _ProvisionState; }
            set { if (_ProvisionState == value) return; var old = _ProvisionState; _ProvisionState = value; OnChanged(old, value, "ProvisionState"); }
        }
        private BotProvisionState _ProvisionState;
        public string SeedRevision
        {
            get { return _SeedRevision; }
            set { if (_SeedRevision == value) return; var old = _SeedRevision; _SeedRevision = value; OnChanged(old, value, "SeedRevision"); }
        }
        private string _SeedRevision;
        public string SeedDigest
        {
            get { return _SeedDigest; }
            set { if (_SeedDigest == value) return; var old = _SeedDigest; _SeedDigest = value; OnChanged(old, value, "SeedDigest"); }
        }
        private string _SeedDigest;
        public string ProvisioningRequestId
        {
            get { return _ProvisioningRequestId; }
            set { if (_ProvisioningRequestId == value) return; var old = _ProvisioningRequestId; _ProvisioningRequestId = value; OnChanged(old, value, "ProvisioningRequestId"); }
        }
        private string _ProvisioningRequestId;
        public string ProvisionDigest
        {
            get { return _ProvisionDigest; }
            set { if (_ProvisionDigest == value) return; var old = _ProvisionDigest; _ProvisionDigest = value; OnChanged(old, value, "ProvisionDigest"); }
        }
        private string _ProvisionDigest;
        public string ConfigurationVersion
        {
            get { return _ConfigurationVersion; }
            set { if (_ConfigurationVersion == value) return; var old = _ConfigurationVersion; _ConfigurationVersion = value; OnChanged(old, value, "ConfigurationVersion"); }
        }
        private string _ConfigurationVersion;
        public string ConfigurationDigest
        {
            get { return _ConfigurationDigest; }
            set { if (_ConfigurationDigest == value) return; var old = _ConfigurationDigest; _ConfigurationDigest = value; OnChanged(old, value, "ConfigurationDigest"); }
        }
        private string _ConfigurationDigest;
        public DateTime CreatedAt
        {
            get { return _CreatedAt; }
            set { if (_CreatedAt == value) return; var old = _CreatedAt; _CreatedAt = value; OnChanged(old, value, "CreatedAt"); }
        }
        private DateTime _CreatedAt;
        public string Issue
        {
            get { return _Issue; }
            set { if (_Issue == value) return; var old = _Issue; _Issue = value; OnChanged(old, value, "Issue"); }
        }
        private string _Issue;
        protected override void OnDeleted() { Character = null; base.OnDeleted(); }
    }
}
