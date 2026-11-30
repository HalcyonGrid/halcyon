/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

/* This version has been heavily modified from it's original version by InWorldz,LLC
 * Beth Reischl - 3/25/2010
 */


using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using LibreMetaverse;
using TransactionInfoBlock = LibreMetaverse.Packets.MoneyBalanceReplyPacket.TransactionInfoBlock;
using log4net;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.CoreModules.Avatar.Dialog;
using Halcyon.Data.SimpleDB;


namespace Halcyon.Region.CoreModules.Avatar.Currency
{
    public class AvatarCurrency : IMoneyModule, IRegionModule
    {
        //
        // Log module
        //
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        //
        // Module vars
        //
        private Dictionary<ulong, Scene> m_scenel = new Dictionary<ulong, Scene>();


        /// <summary>Opens a connection to the economy database; null when no economy database is configured.</summary>
        private Func<ISimpleDB> m_openEconomy;

        /// <summary>
        /// Tests: the economy database is this one (a stand-in or a connection factory of their own). As <see cref="Initialize"/> does with a connection string, a <c>CurrencyAccount</c> that is a name and
        /// is not resolved yet is resolved now.
        /// </summary>
        internal void UseEconomyDatabase(Func<ISimpleDB> open)
        {
            m_openEconomy = open;
            ResolveCurrencyAccount();
        }

        public static UUID DEFAULT_CURRENCY_ACCOUNT_ID = new UUID("efbfe4e6-95c2-4af3-9d27-25a35c2fd575");

        /// <summary>
        /// Setup of the base vars that will be pulled from the ini file
        /// </summary>
        ///

        // [Economy] CurrencyAccount: an id (the default when the setting is absent), or an account's name resolved once, when the module loads (ResolveCurrencyAccount), to the id.
        // The id is UUID.Zero while a name is not resolved: it finds no account, so every charge and refund is refused as when the fee account does not exist.
        private UUID m_currencyAccountId = DEFAULT_CURRENCY_ACCOUNT_ID;
        private string m_currencyAccountName;       // the setting's text when it is a name that is not resolved yet (null otherwise)
        private bool m_currencyAccountRead;         // the setting was read (Initialize runs once for each region of the process; it is read once)
        private bool m_currencyAccountSettled;      // a name has been resolved, or found to name no account or several: not asked again until the process starts
        private readonly object m_currencyAccountLock = new object();

        /// <summary>
        /// The account that receives fees and pays refunds: <b>the one place every payer reads it</b> (a charge, a classified, a refund, a reversal). The configured id, or the id the configured name resolved
        /// to at start; <see cref="UUID.Zero"/> when the name is not resolved (it found no account, found more than one, or could not be looked up: the module then cannot charge and logged why), and then
        /// <see cref="Transfer"/> refuses every payment that names it. Never the default id when a value was given. The setter is for tests.
        /// </summary>
        public UUID CurrencyAccountID
        {
            get { lock (m_currencyAccountLock) { return m_currencyAccountId; } }
            internal set
            {
                lock (m_currencyAccountLock)
                {
                    m_currencyAccountId = value;
                    m_currencyAccountName = null;
                    m_currencyAccountRead = true;
                    m_currencyAccountSettled = true;
                }
            }
        }

        private float EnergyEfficiency = 0f;
        //private ObjectPaid handlerOnObjectPaid;

        private int ObjectCount = 0;
        private int PriceEnergyUnit = 0;
        private int PriceGroupCreate = 0;
        private int PriceObjectClaim = 0;
        private float PriceObjectRent = 0f;
        private float PriceObjectScaleFactor = 0f;
        private int PriceParcelClaim = 0;
        private float PriceParcelClaimFactor = 0f;
        private int PriceParcelRent = 0;
        private int PricePublicObjectDecay = 0;
        private int PricePublicObjectDelete = 0;
        private int PriceRentLight = 0;
        private int PriceUpload = 0;
        private int TeleportMinPrice = 0;
        private int MinDebugMoney = Int32.MinValue;
        private string CurrencySymbol = ConfigSettings.DefaultCurrencySymbol;

        private float TeleportPriceExponent = 0f;

        #region AvatarCurrency Members

        public event ObjectPaid OnObjectPaid;

        public void Initialize(Scene scene, IConfigSource config)
        {
            IConfig economyConfig = config.Configs["Economy"];
            string connstr = String.Empty;
            if (economyConfig == null)
            {
                // No [Economy] section is a free economy: every setting at its documented default, no economy database.
                m_log.Info("[CURRENCY] No economy is configured (no [Economy] section): prices are at their defaults, nothing is charged and no balances are kept.");
                economyConfig = new ConfigSource().AddConfig("Economy");
            }
            else
            {
                connstr = economyConfig.GetString("EconomyConnString", String.Empty);
                if (connstr.Length <= 0) // EconomyConnString not found or blank, try the connection string this code previously used.
                {
                    m_log.Info("[CURRENCY] EconomyConnString not found in INI file section [Economy]. Falling back to legacy usage of ProfileConnString in [Profile].");
                    IConfig profileConfig = config.Configs["Profile"];
                    if (profileConfig != null)
                        connstr = profileConfig.GetString("ProfileConnString", String.Empty);
                }
            }

            // With no connection string there is no economy database: balances are zero and nothing is recorded.
            if (connstr.Length > 0)
            {
                ConnectionFactory connections = new ConnectionFactory("MySQL", connstr);
                m_openEconomy = connections.GetConnection;
            }
            else
            {
                m_openEconomy = null;
            }

            m_log.Info("[CURRENCY] Currency module is activated");

            const int DEFAULT_PRICE_ENERGY_UNIT = 100;
            const int DEFAULT_PRICE_OBJECT_CLAIM = 10;
            const int DEFAULT_PRICE_PUBLIC_OBJECT_DECAY = 4;
            const int DEFAULT_PRICE_PUBLIC_OBJECT_DELETE = 4;
            const int DEFAULT_PRICE_PARCEL_CLAIM = 1;
            const float DEFAULT_PRICE_PARCEL_CLAIM_FACTOR = 1f;
            const int DEFAULT_PRICE_UPLOAD = 0;
            const int DEFAULT_PRICE_RENT_LIGHT = 5;
            const int DEFAULT_TELEPORT_MIN_PRICE = 2;
            const float DEFAULT_TELEPORT_PRICE_EXPONENT = 2f;
            const int DEFAULT_ENERGY_EFFICIENCY = 1;
            const int DEFAULT_PRICE_OBJECT_RENT = 1;
            const int DEFAULT_PRICE_OBJECT_SCALE_FACTOR = 10;
            const int DEFAULT_PRICE_PARCEL_RENT = 1;
            const int DEFAULT_PRICE_GROUP_CREATE = -1;

            PriceEnergyUnit = economyConfig.GetInt("PriceEnergyUnit", DEFAULT_PRICE_ENERGY_UNIT);
            PriceObjectClaim = economyConfig.GetInt("PriceObjectClaim", DEFAULT_PRICE_OBJECT_CLAIM);
            PricePublicObjectDecay = economyConfig.GetInt("PricePublicObjectDecay", DEFAULT_PRICE_PUBLIC_OBJECT_DECAY);
            PricePublicObjectDelete = economyConfig.GetInt("PricePublicObjectDelete", DEFAULT_PRICE_PUBLIC_OBJECT_DELETE);
            PriceParcelClaim = economyConfig.GetInt("PriceParcelClaim", DEFAULT_PRICE_PARCEL_CLAIM);
            PriceParcelClaimFactor = economyConfig.GetFloat("PriceParcelClaimFactor", DEFAULT_PRICE_PARCEL_CLAIM_FACTOR);
            PriceUpload = economyConfig.GetInt("PriceUpload", DEFAULT_PRICE_UPLOAD);
            PriceRentLight = economyConfig.GetInt("PriceRentLight", DEFAULT_PRICE_RENT_LIGHT);
            TeleportMinPrice = economyConfig.GetInt("TeleportMinPrice", DEFAULT_TELEPORT_MIN_PRICE);
            TeleportPriceExponent = economyConfig.GetFloat("TeleportPriceExponent", DEFAULT_TELEPORT_PRICE_EXPONENT);
            EnergyEfficiency = economyConfig.GetFloat("EnergyEfficiency", DEFAULT_ENERGY_EFFICIENCY);
            PriceObjectRent = economyConfig.GetFloat("PriceObjectRent", DEFAULT_PRICE_OBJECT_RENT);
            PriceObjectScaleFactor = economyConfig.GetFloat("PriceObjectScaleFactor", DEFAULT_PRICE_OBJECT_SCALE_FACTOR);
            PriceParcelRent = economyConfig.GetInt("PriceParcelRent", DEFAULT_PRICE_PARCEL_RENT);
            PriceGroupCreate = economyConfig.GetInt("PriceGroupCreate", DEFAULT_PRICE_GROUP_CREATE);

            CurrencySymbol = economyConfig.GetString("CurrencySymbol", CurrencySymbol);

            ReadCurrencyAccountSetting(economyConfig);

            // easy way for all accounts on debug servers to have some cash to test Buy operations and transfers
            MinDebugMoney = economyConfig.GetInt("MinDebugMoney", Int32.MinValue);
            if (MinDebugMoney != Int32.MinValue)
                m_log.InfoFormat("[CURRENCY] MinDebugMoney activated at: {0}", MinDebugMoney);

            ResolveCurrencyAccount();

            scene.RegisterModuleInterface<IMoneyModule>(this);
            IHttpServer httpServer = scene.CommsManager.HttpServer;

            if (m_scenel.ContainsKey(scene.RegionInfo.RegionHandle))
            {
                m_scenel[scene.RegionInfo.RegionHandle] = scene;
            }
            else
            {
                m_scenel.Add(scene.RegionInfo.RegionHandle, scene);
            }

            scene.EventManager.OnNewClient += OnNewClient;
            scene.EventManager.OnMoneyTransfer += MoneyTransferAction;
            scene.EventManager.OnClassifiedPayment += ClassifiedPayment;
            scene.EventManager.OnValidateLandBuy += ValidateLandBuy;
            scene.EventManager.OnLandBuy += processLandBuy;

            /*
            scene.EventManager.OnAvatarEnteringNewParcel += AvatarEnteringParcel;
            scene.EventManager.OnMakeChildAgent += MakeChildAgent;
            scene.EventManager.OnClientClosed += ClientLoggedOut;
            */

        }

        /// <summary>
        /// Reads <c>[Economy] CurrencyAccount</c> once (the module is initialised for each region of the process, with the same configuration): absent or empty is the default id; a value that parses
        /// as a UUID is the id, <b>never looked up by name</b> even if an account has that name; anything else is an account's name, resolved by <see cref="ResolveCurrencyAccount"/>. A value that was given
        /// is never replaced by the default id.
        /// </summary>
        private void ReadCurrencyAccountSetting(IConfig economyConfig)
        {
            lock (m_currencyAccountLock)
            {
                if (m_currencyAccountRead)
                    return;
                m_currencyAccountRead = true;

                string option = economyConfig.GetString("CurrencyAccount", String.Empty).Trim();
                if (option.Length == 0)
                {
                    m_currencyAccountId = DEFAULT_CURRENCY_ACCOUNT_ID;
                    m_currencyAccountSettled = true;
                }
                else if (UUID.TryParse(option, out UUID id))
                {
                    m_currencyAccountId = id;
                    m_currencyAccountSettled = true;
                }
                else
                {
                    m_currencyAccountId = UUID.Zero;
                    m_currencyAccountName = option;
                    m_currencyAccountSettled = false;
                }
            }
        }

        /// <summary>
        /// Resolves <c>[Economy] CurrencyAccount</c> to an id when it is a name: <b>once</b>, when the module loads with its economy database (never per payment), through the table the economy reads for accounts (<c>users</c>:
        /// the account's first and last name as stored, a single-name account's last name being <c>Resident</c>, the name composed as every name lookup does it, matched by the column's collation as a login is).
        /// One account is the answer; none and more than one are each one Error naming the setting and the value and nothing else, and leave the id unresolved (<see cref="UUID.Zero"/>: nothing is charged, the same as a fee account
        /// that does not exist); a lookup that failed is one Error naming the exception's type (not its text) and is tried again the next time the module loads. With no economy database nothing is resolved and nothing is
        /// logged: there is no economy to charge in. A name found or refused stays so until the process restarts.
        /// </summary>
        private void ResolveCurrencyAccount()
        {
            lock (m_currencyAccountLock)
            {
                if (m_currencyAccountSettled || m_currencyAccountName == null || m_openEconomy == null)
                    return;

                string setting = m_currencyAccountName;
                string name = AccountRules.NormalizeName(setting);
                if (name == null)
                {
                    // an unpaired surrogate is no one's name: nothing to ask the database
                    m_log.ErrorFormat("[CURRENCY]: [Economy] CurrencyAccount \"{0}\" names no account: the fee account does not exist, so nothing priced can be charged. Create it, or set CurrencyAccount to the id of one that exists.", setting);
                    m_currencyAccountSettled = true;
                    return;
                }

                AccountRules.SplitUserName(name, out string first, out string last);
                List<Dictionary<string, string>> found;
                try
                {
                    using (ISimpleDB db = m_openEconomy())
                    {
                        found = db.QueryWithResults("SELECT UUID FROM users WHERE username = ?first AND lastname = ?last LIMIT 2",
                            new Dictionary<string, object> { { "?first", first }, { "?last", last } });
                    }
                }
                catch (Exception e)
                {
                    // never the exception's text (it can carry the statement and its values); not settled: the next load asks again
                    m_log.ErrorFormat("[CURRENCY]: [Economy] CurrencyAccount \"{0}\" could not be looked up ({1}): nothing priced can be charged until it is.", setting, e.GetType().Name);
                    return;
                }

                m_currencyAccountSettled = true;
                if (found.Count == 1 && UUID.TryParse(found[0]["UUID"], out UUID id) && id != UUID.Zero)
                {
                    m_currencyAccountId = id;
                    m_log.InfoFormat("[CURRENCY]: [Economy] CurrencyAccount \"{0}\" is the account {1}", setting, id);
                }
                else if (found.Count > 1)
                {
                    m_log.ErrorFormat("[CURRENCY]: [Economy] CurrencyAccount \"{0}\" names more than one account, so nothing priced can be charged. Set CurrencyAccount to the id of the one meant.", setting);
                }
                else
                {
                    m_log.ErrorFormat("[CURRENCY]: [Economy] CurrencyAccount \"{0}\" names no account: the fee account does not exist, so nothing priced can be charged. Create it, or set CurrencyAccount to the id of one that exists.", setting);
                }
            }
        }

        public string GetCurrencySymbol()
        {
            return CurrencySymbol;
        }

        public bool UploadChargeApplies(AssetType type)
        {
            if (PriceUpload <= 0)
                return false;

            return (type == AssetType.Texture) || (type == AssetType.Sound) || (type == AssetType.ImageTGA) || (type == AssetType.TextureTGA) || (type == AssetType.Animation);
        }

        public bool UploadCovered(UUID agentID)
        {
            return AmountCovered(agentID, PriceUpload);
        }

        /// <summary>Charges an upload. False when the charge could not be made (the account does not cover it, or the economy failed): nothing was charged.</summary>
        public bool ApplyUploadCharge(UUID agentID)
        {
            if (PriceUpload <= 0)
                return true;    // nothing to charge

            return ApplyCharge(agentID, (int)MoneyTransactionType.UploadCharge, PriceUpload, "upload") != UUID.Zero;
        }

        public int MeshUploadCharge(int meshCount, int textureCount)
        {
            return (meshCount * PriceUpload) + (textureCount * PriceUpload);
        }

        public bool MeshUploadCovered(UUID agentID, int meshCount, int textureCount)
        {
            int amount = MeshUploadCharge(meshCount, textureCount);
            return AmountCovered(agentID, amount);
        }

        /// <summary>Charges a mesh upload and tells the viewer. False when the charge could not be made: nothing was charged.</summary>
        public bool ApplyMeshUploadCharge(UUID agentID, int meshCount, int textureCount)
        {
            int transAmount = MeshUploadCharge(meshCount, textureCount);
            if (transAmount <= 0)
                return true;    // nothing to charge

            string transDesc = "mesh upload";
            int transCode = (int)MoneyTransactionType.UploadCharge;
            UUID transID = ApplyCharge(agentID, transCode, transAmount, transDesc);
            if (transID == UUID.Zero)
                return false;

            // The viewer notifies the user for most upload transactions, except for mesh uploads.
            // So if there's a client, notify them now.
            AfterPayment("the mesh upload's notice", () =>
            {
                IClientAPI client = LocateClientObject(agentID);
                if (client != null)
                {
                    TransactionInfoBlock transInfo = new TransactionInfoBlock();
                    transInfo.Amount = transAmount;
                    transInfo.TransactionType = transCode;
                    transInfo.SourceID = agentID;
                    transInfo.DestID = UUID.Zero;
                    transInfo.IsSourceGroup = false;
                    transInfo.IsDestGroup = false;
                    transInfo.ItemDescription = Util.StringToBytes256(transDesc);

                    string message;
                    if (String.IsNullOrEmpty(transDesc))
                        message = "You paid " + CurrencySymbol + transAmount.ToString() + ".";
                    else
                        message = "You paid " + CurrencySymbol + transAmount.ToString() + " for " + transDesc + ".";
                    SendMoneyBalanceTransaction(client, transID, true, message, transInfo);
                }
            });
            return true;
        }

        public bool GroupCreationCovered(UUID agentID)
        {
            return AmountCovered(agentID, PriceGroupCreate);
        }

        /// <summary>Charges the creation of a group. False when the charge could not be made: nothing was charged.</summary>
        public bool ApplyGroupCreationCharge(UUID agentID)
        {
            if (PriceGroupCreate <= 0)
                return true;    // nothing to charge

            return ApplyCharge(agentID, (int)MoneyTransactionType.GroupCreate, PriceGroupCreate, "group creation") != UUID.Zero;
        }

        /// <summary>
        /// Charges <paramref name="agentID"/> <paramref name="transAmount"/> in favour of the system account, as one transfer (<see cref="Transfer"/>). The transaction number as a UUID; <see cref="UUID.Zero"/>
        /// when nothing was charged: the account does not cover it, the economy is not there or failed, or the amount is not above zero (there is nothing to charge). Never an exception.
        /// </summary>
        // transCode is the transaction code, e.g. 1101 for uploads
        public UUID ApplyCharge(UUID agentID, int transCode, int transAmount, string transDesc)
        {
            // for transCodes, see comments at EOF
            MoneyMove move = Transfer(agentID, CurrencyAccountID, transAmount, transCode, transDesc, retryOnDeadlock: true);
            return move.Paid ? move.Id : UUID.Zero;
        }

        public void PostInitialize()
        {
        }

        public void Close()
        {
        }

        public string Name
        {
            get { return "AvatarCurrency"; }
        }

        public bool IsSharedModule
        {
            get { return true; }
        }

        #endregion

        public EconomyData GetEconomyData()
        {
            EconomyData edata = new EconomyData();
            edata.ObjectCount = ObjectCount;
            edata.PriceEnergyUnit = PriceEnergyUnit;
            edata.PriceGroupCreate = PriceGroupCreate;
            edata.PriceObjectClaim = PriceObjectClaim;
            edata.PriceObjectRent = PriceObjectRent;
            edata.PriceObjectScaleFactor = PriceObjectScaleFactor;
            edata.PriceParcelClaim = PriceParcelClaim;
            edata.PriceParcelClaimFactor = PriceParcelClaimFactor;
            edata.PriceParcelRent = PriceParcelRent;
            edata.PricePublicObjectDecay = PricePublicObjectDecay;
            edata.PricePublicObjectDelete = PricePublicObjectDelete;
            edata.PriceRentLight = PriceRentLight;
            edata.PriceUpload = PriceUpload;
            edata.TeleportMinPrice = TeleportMinPrice;
            return edata;
        }

        private void OnNewClient(IClientAPI client)
        {
            client.OnEconomyDataRequest += EconomyDataRequestHandler;
            //client.OnMoneyBalanceRequest += GetClientFunds(client);
            client.OnRequestPayPrice += requestPayPrice;
            client.OnObjectBuy += ObjectBuy;
            client.OnMoneyBalanceRequest += OnMoneyBalanceRequest;
        }


        private void EconomyDataRequestHandler(IClientAPI client, UUID agentID)
        {
            // The prim capacity is the region's own count limit (the module is shared by every region of the process, so it asks the client's region).
            client.SendEconomyData(EnergyEfficiency, client.Scene.RegionInfo.PrimLimit, ObjectCount, PriceEnergyUnit,
                    PriceGroupCreate, PriceObjectClaim, PriceObjectRent, PriceObjectScaleFactor,
                    PriceParcelClaim, PriceParcelClaimFactor, PriceParcelRent, PricePublicObjectDecay,
                    PricePublicObjectDelete, PriceRentLight, PriceUpload, TeleportMinPrice, TeleportPriceExponent);
        }


        private void OnMoneyBalanceRequest(IClientAPI remoteClient, UUID agentID, UUID sessionID, UUID TransactionID)
        {
            Util.FireAndForget(delegate(object obj)
            {
                SendMoneyBalance(remoteClient);
            });
        }


        /// <summary>
        /// Get the Current Balance
        /// </summary>
        /// <param name="avatarID">UUID of the avatar we're getting balance for</param>
        /// <returns></returns>
        internal long CurrentBalance(UUID avatarID)
        {
            return getCurrentBalance(avatarID);
        }

        private long getCurrentBalance(UUID avatarID)
        {
            long avatarFunds = 0;

            if (m_openEconomy == null)
                return Math.Max(avatarFunds, MinDebugMoney);    // no economy database: nobody has anything

            using (ISimpleDB db = m_openEconomy())
            {
                const string TOTALS_SEARCH = "SELECT total FROM economy_totals WHERE user_id=?avatarID";
                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?avatarID", avatarID);

                List<Dictionary<string, string>> fundsResult = db.QueryWithResults(TOTALS_SEARCH, parms);

                if (fundsResult.Count == 1)
                {
                    avatarFunds = Convert.ToInt64(fundsResult[0]["total"], CultureInfo.InvariantCulture);
                }
                else if (fundsResult.Count > 1)
                {
                    //something is horribly wrong
                    m_log.ErrorFormat("[CURRENCY]: Multiple currency totals found for {0}. Table corrupt?", avatarID);
                    avatarFunds = 0;
                }
                // no row: the account has never taken part in a payment, a balance of nothing (core upgrade 21 made a row for every account that has transactions, and the totals trigger makes one at an account's first credit); a read writes nothing


                if (avatarFunds < MinDebugMoney)    // only if configfile has MinDebugMoney=nnn
                    avatarFunds = MinDebugMoney;    // allow testing with fake money that restocks on login

                return avatarFunds;
            }
        }

        // The balance row of an account that has none, made empty. Every account that has transactions has a row (core upgrade 21 back-fills them and its trigger is an upsert: an account's first credit makes the row),
        // so a missing row is an account that has never been paid, and nothing but zero is true of it. INSERT IGNORE: another process may make it at the same moment.
        private const string TOTALS_EMPTY_ROW = "INSERT IGNORE INTO economy_totals (user_id, total) VALUES (?avatarID, 0);";

        /// <summary>
        /// Send the Balance to the viewer
        /// </summary>
        /// <param name="client">Client requesting information</param>
        /// <remarks>
        /// <b>Never throws</b> (handoff brief 117 review F1): it runs after money moved, and the balance is read on a new connection and the viewer's send can fail. A payment is made or it is not; an exception
        /// here would turn a payment that was made into a failed purchase (a buyer charged and the parcel, the classified or the mesh not delivered, a script told of an error for money that moved).
        /// A notification that could not be sent is logged at Warning, by the type of its exception only.
        /// </remarks>
        private void SendMoneyBalanceTransaction(IClientAPI client, UUID transaction, bool success, string transactionDescription, TransactionInfoBlock transInfo)
        {
            AfterPayment("the balance notification", () =>
            {
                UUID avatarID = client.AgentId;
                long avatarFunds = getCurrentBalance(avatarID);
                // the viewer's balance is a signed 32-bit number
                client.SendMoneyBalance(transaction, success, transactionDescription, (int)Math.Clamp(avatarFunds, int.MinValue, int.MaxValue), transInfo);
            });
        }

        /// <summary>
        /// Runs something that follows a payment that was made (a message, a balance, an event for a script) so that it cannot undo it: whatever it throws is logged at Warning (the exception's type only: its text
        /// can carry a statement and its values) and the caller goes on. Every step after a successful <see cref="Transfer"/> that is not itself the delivery runs through this.
        /// </summary>
        private void AfterPayment(string what, Action tell)
        {
            try
            {
                tell();
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[CURRENCY]: {0} could not be sent after the payment was made: {1}", what, e.GetType().Name);
            }
        }

        // Send a pure balance notification only.
        private void SendMoneyBalance(IClientAPI client)
        {
            SendMoneyBalanceTransaction(client, UUID.Zero, true, String.Empty, null);
        }

        /// <summary>What <see cref="MoveMoney"/> did. <c>Paid</c> is the only outcome in which money moved.</summary>
        internal enum MoneyMoveOutcome { Paid, InvalidAmount, InvalidParty, InsufficientFunds, ServiceError }

        /// <summary>The answer of <see cref="Transfer"/>: whether the money moved, and the number of the transaction it was recorded as (0 for a move of nothing).</summary>
        internal readonly struct MoneyMove
        {
            public readonly MoneyMoveOutcome Outcome;
            public readonly ulong Number;

            public MoneyMove(MoneyMoveOutcome outcome, ulong number)
            {
                Outcome = outcome;
                Number = number;
            }

            public bool Paid { get { return Outcome == MoneyMoveOutcome.Paid; } }

            /// <summary>The transaction number in a UUID (the form the viewer takes), <see cref="UUID.Zero"/> when none was recorded.</summary>
            public UUID Id { get { return Number == 0 ? UUID.Zero : new UUID(Number); } }
        }

        /// <summary>Whether an exception is the database saying a deadlock rolled the transaction back (error 1213): nothing of it was kept, so all of it may be run again.</summary>
        internal static bool IsDeadlock(Exception e)
        {
            for (Exception cause = e; cause != null; cause = cause.InnerException)
            {
                if (cause is MySqlConnector.MySqlException mysql && mysql.Number == 1213)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// <b>The one way money moves between accounts</b> (handoff briefs 105 S1-11 and 117): <paramref name="amount"/> from one account to another in <b>one database transaction</b> that holds both balance rows.
        /// The rows of <c>economy_totals</c> are locked with <c>SELECT ... FOR UPDATE</c> before anything is written, the payer's and the payee's, <b>always in the same order (by account id)</b>, so a second payment
        /// from the same account, in this process or another, waits for this one to commit and then reads the balance it left (the check "enough money" and the two rows that spend it cannot be separated by anyone
        /// else's payment: no overdraw), and two payments that cross each other (A pays B while B pays A) take the same two locks in the same order and cannot deadlock on them. The totals trigger then
        /// updates rows this transaction already holds. The credit and the debit are committed together or not at all. An account that has no balance row yet gets an empty one <b>before the transaction begins</b> (autocommit <c>INSERT IGNORE</c>, so a
        /// concurrent maker is no error): a locking read of a key that is not there locks the gap it would be in, and first touches of different new accounts then deadlock. (Core upgrade 21 back-filled every account that has
        /// transactions and made the trigger an upsert, so a missing row is an account that was never paid: it is empty, not summed.) What can still go wrong is the database's, and fails cleanly (the exception is thrown
        /// with nothing kept; <see cref="Transfer"/> runs an avatar's payment again once): a deadlock with a writer outside this code, and a lock wait that times out.
        /// The balance is the larger of the stored total and <paramref name="minDebugMoney"/> (the test setting's floor), and with <paramref name="allowOverdraw"/> (a reversal of a payment) it is not checked at all:
        /// a reversal gives money back and cannot be refused for the account that must give it.
        /// </summary>
        internal static MoneyMoveOutcome MoveMoney(ISimpleDB db, UUID sourceAvatarID, UUID destAvatarID, int amount, int type, string description, int minDebugMoney, long unixTime, out ulong transactionNumber, bool allowOverdraw = false)
        {
            transactionNumber = 0;
            if (amount <= 0)
                return MoneyMoveOutcome.InvalidAmount;

            // Before the transaction, in autocommit, so that nothing is held while the rows are locked below: both must be accounts (a payer who pays himself is one row) ...
            Dictionary<string, object> who = new Dictionary<string, object> { { "?sourceAvatarID", sourceAvatarID }, { "?destAvatarID", destAvatarID } };
            List<Dictionary<string, string>> found = db.QueryWithResults("SELECT COUNT(*) as matchCount FROM users WHERE UUID IN (?sourceAvatarID, ?destAvatarID);", who);
            string expected = sourceAvatarID == destAvatarID ? "1" : "2";
            if (found.Count != 1 || found[0]["matchCount"] != expected)
                return MoneyMoveOutcome.InvalidParty;

            // ... and an account that has no balance row gets an empty one now. SELECT ... FOR UPDATE on a key that is not there locks the gap it would be in (REPEATABLE READ), and the first
            // touches of two different new accounts in one gap deadlock (review F6): with the rows made first every locking read below finds its row. An empty row is the truth about an account
            // that was never paid, so it is made even when the payment is then refused.
            foreach (UUID party in sourceAvatarID == destAvatarID ? new[] { sourceAvatarID } : new[] { sourceAvatarID, destAvatarID })
            {
                Dictionary<string, object> account = new Dictionary<string, object> { { "?avatarID", party } };
                if (db.QueryWithResults("SELECT total FROM economy_totals WHERE user_id = ?avatarID", account).Count == 0)
                    db.QueryNoResults(TOTALS_EMPTY_ROW, account);
            }

            using (ITransaction transaction = db.BeginTransaction())
            {
                // the balance rows, locked in one order for every payment
                long payerBalance = 0;
                UUID[] order = string.CompareOrdinal(sourceAvatarID.ToString(), destAvatarID.ToString()) <= 0 ? new[] { sourceAvatarID, destAvatarID } : new[] { destAvatarID, sourceAvatarID };
                for (int i = 0; i < order.Length; i++)
                {
                    if (i > 0 && order[i] == order[0])
                        break;      // paying himself: one row
                    long balance = LockBalance(db, order[i]);
                    if (order[i] == sourceAvatarID)
                        payerBalance = balance;
                }

                if (!allowOverdraw)
                {
                    if (payerBalance < minDebugMoney)
                        payerBalance = minDebugMoney;
                    if (payerBalance < amount)
                        return MoneyMoveOutcome.InsufficientFunds;
                }

                Dictionary<string, object> parms = new Dictionary<string, object>
                {
                    { "?sourceAvatarID", sourceAvatarID }, { "?destAvatarID", destAvatarID }, { "?amount", amount }, { "?debit", -amount },
                    { "?type", type }, { "?description", description }, { "?time", unixTime },
                };
                db.QueryNoResults("insert into economy_transaction (sourceAvatarID, destAvatarID, transactionAmount, transactionType, transactionDescription, timeOccurred) " +
                    "VALUES (?sourceAvatarID, ?destAvatarID, ?amount, ?type, ?description, ?time)", parms);
                List<Dictionary<string, string>> last = db.QueryWithResults("SELECT LAST_INSERT_ID() AS id;", new Dictionary<string, object>());
                ulong number = Convert.ToUInt64(last[0]["id"], CultureInfo.InvariantCulture);
                db.QueryNoResults("insert into economy_transaction (sourceAvatarID, destAvatarID, transactionAmount, transactionType, transactionDescription, timeOccurred) " +
                    "VALUES (?destAvatarID, ?sourceAvatarID, ?debit, ?type, ?description, ?time)", parms);

                transaction.Commit();
                transactionNumber = number;
                return MoneyMoveOutcome.Paid;
            }
        }

        /// <summary>Locks an account's balance row (<c>FOR UPDATE</c>) and reads it, making an empty row first when the account has none (an account that was never paid). Inside a transaction.</summary>
        private static long LockBalance(ISimpleDB db, UUID accountId)
        {
            const string LOCK = "SELECT total FROM economy_totals WHERE user_id = ?avatarID FOR UPDATE";
            Dictionary<string, object> account = new Dictionary<string, object> { { "?avatarID", accountId } };
            List<Dictionary<string, string>> totals = db.QueryWithResults(LOCK, account);
            if (totals.Count == 0)
            {
                db.QueryNoResults(TOTALS_EMPTY_ROW, account);
                totals = db.QueryWithResults(LOCK, account);
            }
            return totals.Count == 1 ? Convert.ToInt64(totals[0]["total"], CultureInfo.InvariantCulture) : 0L;
        }

        /// <summary>
        /// Moves <paramref name="amount"/> from one account to another through <see cref="MoveMoney"/>, and says what happened: never an exception, and money moved if and only if the answer is <c>Paid</c>.
        /// An amount of 0 moves nothing and records nothing (<c>Paid</c>, no transaction number: a free sale or a parcel at no price needs no row). A negative amount is refused. With no economy database
        /// nothing can be recorded and no payment is made. A database failure is <c>ServiceError</c> (logged by its type only: its text can carry the statement and its values), the transaction rolled back.
        /// <paramref name="retryOnDeadlock"/> (for a payment an avatar asked for) runs the whole transfer once more when the database rolled it back as a deadlock victim: after a rollback nothing was kept, so
        /// running it again cannot pay twice. A reversal (<paramref name="allowOverdraw"/>) gives money back to an account that paid and is not refused for the balance of the one that must return it.
        /// </summary>
        internal MoneyMove Transfer(UUID from, UUID to, int amount, int type, string description, bool retryOnDeadlock = false, bool allowOverdraw = false)
        {
            if (amount < 0)
                return new MoneyMove(MoneyMoveOutcome.InvalidAmount, 0);
            if (amount == 0)
                return new MoneyMove(MoneyMoveOutcome.Paid, 0);
            if (m_openEconomy == null)
                return new MoneyMove(MoneyMoveOutcome.ServiceError, 0);    // no economy database: nothing can be recorded
            if (from == UUID.Zero || to == UUID.Zero)
                return new MoneyMove(MoneyMoveOutcome.InvalidParty, 0);    // no account has the zero id: among others the fee account whose name was not resolved (CurrencyAccountID)
            if (description != null && description.Length > 255)
                description = TextLimits.TruncateUtf16(description, 255);   // the column holds 255

            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (ISimpleDB db = m_openEconomy())
                    {
                        MoneyMoveOutcome outcome = MoveMoney(db, from, to, amount, type, description, MinDebugMoney, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), out ulong number, allowOverdraw);
                        return new MoneyMove(outcome, number);
                    }
                }
                catch (Exception e)
                {
                    if (retryOnDeadlock && attempt == 0 && IsDeadlock(e))
                    {
                        m_log.Debug("[CURRENCY]: a payment was the victim of a deadlock and is run again");
                        continue;
                    }

                    // A failed or deadlocked transaction was rolled back: nothing moved. Never the exception's text (it can carry the statement and its values).
                    m_log.ErrorFormat("[CURRENCY]: a payment failed and was rolled back: {0}", e.GetType().Name);
                    return new MoneyMove(MoneyMoveOutcome.ServiceError, 0);
                }
            }
        }

        // Returns the transaction ID that shows up in the transaction history.
        public string ObjectGiveMoney(UUID objectID, UUID sourceAvatarID, UUID destAvatarID, int amount, out string reason)
        {
            reason = String.Empty;
            if (amount <= 0)
            {
                reason = "INVALID_AMOUNT";
                return String.Empty;
            }

            if (m_openEconomy == null)
            {
                // No economy database: no balances are kept and nothing can be recorded, so nothing can be paid (a MinDebugMoney balance is a balance of nothing: the payment
                // would "succeed" and no money would move).
                reason = "SERVICE_ERROR";
                return String.Empty;
            }

            SceneObjectPart part = findPrim(objectID);
            if (part == null)
            {
                reason = "MISSING_PERMISSION_DEBIT";    // if you can't find it, no perms either
                return String.Empty;
            }

            string objName = part.ParentGroup.RootPart.Name;
            Vector3 pos = part.AbsolutePosition;
            int posx = (int)(pos.X + 0.5);
            int posy = (int)(pos.Y + 0.5);
            int posz = (int)(pos.Z + 0.5);
            string description = String.Format("Paid {0} via {1} in {2} at <{3},{4},{5}>",
                resolveAgentName(destAvatarID), objName, 
                part.ParentGroup.Scene.RegionInfo.RegionName, posx, posy, posz);
            int transType = (int)MoneyTransactionType.ObjectPays;

            // Everything that needs no database is done: the money moves in one transaction (Transfer). A script that is refused is told and may ask again; nothing is run again here.
            MoneyMove move = Transfer(sourceAvatarID, destAvatarID, amount, transType, description);
            if (!move.Paid)
            {
                // Nothing moved: not enough money, no such avatar to pay or to pay from (it is not the success "0" it was once taken for), an amount that is not above zero, or the economy failed.
                reason = move.Outcome == MoneyMoveOutcome.InsufficientFunds ? "LINDENDOLLAR_INSUFFICIENTFUNDS"
                    : move.Outcome == MoneyMoveOutcome.InvalidAmount ? "INVALID_AMOUNT"
                    : move.Outcome == MoneyMoveOutcome.InvalidParty ? "INVALID_DESTINATION" : "SERVICE_ERROR";
                return String.Empty;
            }

            ulong transactionNumber = move.Number;
            UUID transID = new UUID(transactionNumber);
            // the transID UUID is actually a ulong stored in a UUID.
            string result = transID.GetULong().ToString();
            reason = String.Empty;

            // The money moved: the script is told so whatever the notices below do (it would pay again if it were told of an exception).
            AfterPayment("the notices of a script's payment", () =>
            {
                TransactionInfoBlock transInfo = new TransactionInfoBlock();
                transInfo.Amount = amount;
                transInfo.TransactionType = transType;
                transInfo.SourceID = sourceAvatarID;
                transInfo.DestID = destAvatarID;
                transInfo.IsSourceGroup = false;
                transInfo.IsDestGroup = false;
                transInfo.ItemDescription = Util.StringToBytes256(objName);

                IClientAPI sourceAvatarClient = LocateClientObject(sourceAvatarID);
                if (sourceAvatarClient == null)
                {
                    // Just a quick catch for a null reference, just cause they can't be found doesn't
                    // mean the item can't pay out the money.
                }
                else
                {
                    string sourceText = objName + " paid out " + CurrencySymbol + amount + " to " + resolveAgentName(destAvatarID);
                    SendMoneyBalanceTransaction(sourceAvatarClient, transID, true, sourceText, transInfo);
                }

                IClientAPI destAvatarClient = LocateClientObject(destAvatarID);
                if(destAvatarClient == null)
                {
                    // Quick catch due to scene issues, don't want to it to fall down if
                    // the destination avatar is not in the same scene list or online at all.
                } else
                {
                    string destText = "You were paid " + CurrencySymbol + amount + " by " + part.ParentGroup.Name;
                    SendMoneyBalanceTransaction(destAvatarClient, transID, true, destText, transInfo);
                }
            });

            return result;
        }

        private bool CheckPayObjectAmount(SceneObjectPart part, int amount)
        {
            SceneObjectPart root = part.ParentGroup.RootPart;
            if (amount < 0)
                return false;   // must be positive amount
            if (part.ParentGroup.RootPart.PayPrice[0] != SceneObjectPart.PAY_HIDE)
                return true;    // any other value is legal
            for (int x = 1; x <= 4; x++)
            {
                if (root.PayPrice[x] == SceneObjectPart.PAY_DEFAULT)
                {   // amount is only implied, check the implied value
                    switch (x)
                    {
                        case 1:
                            if (amount == SceneObjectPart.PAY_DEFAULT1)
                                return true;
                            break;
                        case 2:
                            if (amount == SceneObjectPart.PAY_DEFAULT2)
                                return true;
                            break;
                        case 3:
                            if (amount == SceneObjectPart.PAY_DEFAULT3)
                                return true;
                            break;
                        case 4:
                            if (amount == SceneObjectPart.PAY_DEFAULT4)
                                return true;
                            break;
                    }
                }
                else
                {   // not PAY_DEFAULT, a specific amount on the button
                    if (amount == part.ParentGroup.RootPart.PayPrice[x])
                        return true;    // it's one of the legal amounts listed
                }
            }
            return false;   // not one of the listed amounts
        }

        // Returns true if the operation should be blocked.
        private static IMuteListModule m_muteListModule = null;
        private bool IsMutedObject(SceneObjectGroup group, UUID senderID)
        {
            // This may seem backwards but if the payer has this object
            // or its owner muted, the object cannot give anything back
            // for payment. Do not allow payment to objects that are muted.
            if (m_muteListModule == null)
                m_muteListModule = group.Scene.RequestModuleInterface<IMuteListModule>();
            if (m_muteListModule == null)
                return false;

            // payer has object owner muted?
            if (m_muteListModule.IsMuted(group.OwnerID, senderID))
                return true;

            // payer has the object muted?
            if (m_muteListModule.IsMuted(group.UUID, senderID))
                return true;

            // neither the object nor owner are muted
            return false;
        }

        /// <summary>
        /// What a payer or buyer is told when the object is owned by a group (deeded to it). A group has no account yet, so nothing can be paid to one: no money moves, nothing is delivered and no
        /// <c>money</c> event is raised, the same rule group land already has. A price of 0 pays nobody and is not refused.
        /// </summary>
        private const string GroupOwnedObjectRefusal = "Group-owned objects cannot be paid until group money exists.";

        /// <summary>What the payer is told when a transfer that was asked for did not happen.</summary>
        private static string RefusalText(MoneyMoveOutcome outcome)
        {
            switch (outcome)
            {
                case MoneyMoveOutcome.InsufficientFunds: return "Insufficient funds at this time";
                case MoneyMoveOutcome.InvalidParty: return "Payment failed. The payee cannot be paid.";
                case MoneyMoveOutcome.InvalidAmount: return "Payment failed. That amount cannot be paid.";
                default: return "Payment failed. Please try again later.";
            }
        }

        private void MoneyTransferAction(Object osender, EventManager.MoneyTransferArgs e)
        {
            if (e.amount < 0) return;

            //ScenePresence sourceAvatar = m_scene.GetScenePresence(e.sender);
            //IClientAPI sourceAvatarClient = sourceAvatar.ControllingClient;
            UUID sourceAvatarID = e.sender;
            int transType = e.transactiontype;
            string transDesc = e.description;
            UUID destAvatarID = e.receiver;
            int transAmount = e.amount;
            IClientAPI sourceAvatarClient;
            IClientAPI destAvatarClient;
            string sourceText = String.Empty;
            string destText = String.Empty;

            TransactionInfoBlock transInfo = new TransactionInfoBlock();
            transInfo.Amount = transAmount;
            transInfo.TransactionType = transType;
            transInfo.SourceID = sourceAvatarID;
            transInfo.DestID = destAvatarID;
            transInfo.IsSourceGroup = false;
            transInfo.IsDestGroup = false;
            transInfo.ItemDescription = new byte[0];

            sourceAvatarClient = LocateClientObject(sourceAvatarID);
            if (sourceAvatarClient == null)
            {
                m_log.Debug("[CURRENCY]: Source Avatar not found!");
                return;
            }

            // The viewer asks for one of two things, a gift to an avatar or a payment to an object; the server decides what every other transaction is. A type it chose is not stored.
            if (transType != (int)MoneyTransactionType.Gift && transType != (int)MoneyTransactionType.PayObject)
            {
                sourceAvatarClient.SendAgentAlertMessage("That kind of payment cannot be made this way.", false);
                return;
            }

            if (transType == (int)MoneyTransactionType.PayObject)
            {
                SceneObjectPart part = findPrim(e.receiver);
                if (part == null)
                {
                    sourceAvatarClient.SendAgentAlertMessage("Payment failed. That object is not here.", false);
                    return;
                }

                if (!CheckPayObjectAmount(part, e.amount))
                {
                    sourceAvatarClient.SendAgentAlertMessage("Invalid amount used for payment to object.", false);
                    return;
                }

                // An object deeded to a group has a group for an owner, and a group has no account to pay.
                if (transAmount > 0 && part.ParentGroup.RootPart.IsGroupDeeded)
                {
                    sourceAvatarClient.SendAgentAlertMessage(GroupOwnedObjectRefusal, false);
                    return;
                }

                // Check if the object or owner are muted.
                if (IsMutedObject(part.ParentGroup, sourceAvatarID))
                {
                    sourceAvatarClient.SendAgentAlertMessage("Cannot give money to an object or object owner that you have muted. If the viewer has automatically unblocked the owner, you can retry payment.", false);
                    return;
                }

                destAvatarID = part.OwnerID;
                destAvatarClient = LocateClientObject(destAvatarID);

                Vector3 pos = part.AbsolutePosition;
                int posx = (int)(pos.X + 0.5);  // round to nearest
                int posy = (int)(pos.Y + 0.5);  // round to nearest
                int posz = (int)(pos.Z + 0.5);  // round to nearest

                transInfo.DestID = destAvatarID;
                transInfo.ItemDescription = Util.StringToBytes256(part.ParentGroup.RootPart.Name);

                transDesc = String.Format("Paid {0} via object {1} in {2} at <{3},{4},{5}>", resolveAgentName(destAvatarID), part.ParentGroup.Name, part.ParentGroup.Scene.RegionInfo.RegionName, posx, posy, posz);
                sourceText = "You paid " + resolveAgentName(destAvatarID) + " " + CurrencySymbol + transAmount + " via " + part.ParentGroup.Name;
                destText = resolveAgentName(sourceAvatarID) + " paid you " + CurrencySymbol + transAmount;
            }
            else
            {
                destAvatarID = (e.receiver);
                destAvatarClient = LocateClientObject(destAvatarID);
                if (destAvatarClient == null)
                {
                }
                else if (LocateSceneClientIn(destAvatarID).GetScenePresence(destAvatarID).IsBot)
                {
                    sourceAvatarClient.SendAgentAlertMessage("You cannot pay a bot.", false);
                    return;
                }
                transDesc = "Gift";
                sourceText = "You paid " + resolveAgentName(destAvatarID) + " " + CurrencySymbol + transAmount;
                destText = resolveAgentName(sourceAvatarID) + " paid you " + CurrencySymbol + transAmount;
            }

            if (transAmount > 0)
            {   // allow users with negative balances to buy freebies
                long avatarFunds = getCurrentBalance(sourceAvatarID);
                if (avatarFunds < transAmount)
                {
                    sourceAvatarClient.SendAgentAlertMessage("Insufficient funds at this time", false);
                    return;
                }
            }

            UUID transID = UUID.Zero;
            if (sourceAvatarID != destAvatarID)
            {
                // The one transfer checks the balance again under its lock, so a payment that raced another is refused here, and nothing below happens unless the money moved.
                MoneyMove move = Transfer(sourceAvatarID, destAvatarID, transAmount, transType, transDesc, retryOnDeadlock: true);
                if (!move.Paid)
                {
                    sourceAvatarClient.SendAgentAlertMessage(RefusalText(move.Outcome), false);
                    return;
                }
                transID = move.Id;
            }
            // else: catching here, they can test but no reason to stuff crap in the db for testing

            //if this is a scripted transaction let the script know money has changed hands
            if (transType == (int)MoneyTransactionType.PayObject)
            {
                AfterPayment("the money event", () => OnObjectPaid?.Invoke(e.receiver, sourceAvatarID, transAmount));
            }

            SendMoneyBalanceTransaction(sourceAvatarClient, transID, true, sourceText, transInfo);

            if (destAvatarClient == null)
            {
                // don't want to do anything, as they can not be found, this is ugly but will suffice
                // until we get the scene working correctly to pull every avatar
            }
            else
            {
                SendMoneyBalanceTransaction(destAvatarClient, transID, true, destText, transInfo);
            }

        }

        private void ClassifiedPayment(Object osender, EventManager.ClassifiedPaymentArgs e)
        {
            IClientAPI remoteClient = (IClientAPI)osender;
            e.mIsAuthorized = false;

            int costToApply = e.mUpdatedPrice - e.mOrigPrice;
            if (costToApply > 0)    // no refunds for lower prices
            {
                // Handle the actual money transaction here.
                long avatarFunds = getCurrentBalance(e.mBuyerID);
                if (avatarFunds < costToApply)
                {
                    string costText = String.Empty;
                    if (e.mOrigPrice != 0) // this is an updated classified
                        costText = "increase ";
                    remoteClient.SendAgentAlertMessage("The classified price " + costText + " (" + CurrencySymbol + costToApply.ToString() + ") exceeds your current balance (" + avatarFunds.ToString() + ").", true);
                    return;
                }
            }

            if (e.mIsPreCheck)
            {
                e.mIsAuthorized = true;
                return;
            }

            // perform actual money transaction: the classified is authorised only when the charge was made
            if (costToApply > 0)
            {
                MoneyMove move = Transfer(e.mBuyerID, CurrencyAccountID, costToApply, (int)MoneyTransactionType.ClassifiedCharge, e.mDescription, retryOnDeadlock: true);
                if (!move.Paid)
                {
                    remoteClient.SendAgentAlertMessage("The classified ad could not be paid for. " + RefusalText(move.Outcome), false);
                    return;
                }
            }
            e.mIsAuthorized = true;
            SendMoneyBalance(remoteClient);   // send balance update

            AfterPayment("the classified's notice", () =>
            {
                if (e.mOrigPrice == 0) // this is an initial classified charge.
                    remoteClient.SendAgentAlertMessage("You have paid " + CurrencySymbol + costToApply.ToString() + " for this classified ad.", false);
                else  // this is an updated classified
                    remoteClient.SendAgentAlertMessage("You have paid an additional " + CurrencySymbol + costToApply.ToString() + " for this classified ad.", false);
            });
        }

        /// <summary>Hands a bought object, copy or contents to the buyer (<see cref="Scene.PerformObjectBuy"/>); tests: a delivery that fails.</summary>
        internal Func<Scene, IClientAPI, UUID, uint, byte, bool> ObjectDelivery = (scene, client, category, localID, saleType) => scene.PerformObjectBuy(client, category, localID, saleType);

        /// <summary>
        /// Gives back a charge made in favour of the system account (an upload, a classified, a group's creation) whose service was not delivered: the amount moves from the system account to the agent as a refund,
        /// and is never refused for the system account's balance. True when the money went back (and when there was nothing to give back); false is logged at Error with the agent and the amount, for someone to put right.
        /// </summary>
        public bool RefundCharge(UUID agentID, int amount, string transDesc)
        {
            if (amount <= 0)
                return true;

            MoneyMove move = Transfer(CurrencyAccountID, agentID, amount, (int)MoneyTransactionType.RefundPurchase, transDesc, retryOnDeadlock: true, allowOverdraw: true);
            if (!move.Paid)
                m_log.ErrorFormat("[CURRENCY]: a charge of {0} to {1} could not be refunded after its service failed ({2}): put it right by hand", amount, agentID, move.Outcome);
            return move.Paid;
        }

        public void ObjectBuy(IClientAPI remoteClient, UUID agentID, UUID sessionID, UUID groupID, UUID categoryID,
                uint localID, byte saleType, int salePrice)
        {
            if (salePrice < 0) return;

            if (salePrice > 0)
            {   // allow users with negative balances to buy freebies
                long avatarFunds = getCurrentBalance(agentID);
                if (avatarFunds < salePrice)
                {
                    // The viewer runs a check on monies balance, however, let's make sure another viewer
                    // can't exploit this by removing and check their funds ourselves.
                    remoteClient.SendAgentAlertMessage("Insufficient funds to purchase this item!", false);
                    return;
                }
            }

            IClientAPI sourceAvatarClient = LocateClientObject(remoteClient.AgentId) ?? remoteClient;

            Scene s = LocateSceneClientIn(remoteClient.AgentId);
            if (s == null)
            {
                sourceAvatarClient.SendAgentAlertMessage("Purchase failed. You are not in a region that can sell this.", false);
                return;
            }

            SceneObjectPart objectPart = s.GetSceneObjectPart(localID);
            if (objectPart == null)
            {
                sourceAvatarClient.SendAgentAlertMessage("Purchase failed. The object was not found.", false);
                return;
            }

            // One buyer at a time for one object: everything from here to the reversal is under the object's lock, so every fact below is read after any earlier buyer finished (an object sold as the
            // original is then no longer for sale, and its owner is the first buyer), and a second buyer is refused before he is charged (handoff brief 117, review finding F2).
            using (SaleLock.Hold(objectPart.ParentGroup.UUID))
                ObjectBuyUnderLock(remoteClient, agentID, categoryID, localID, saleType, salePrice, s, sourceAvatarClient, objectPart);
        }

        /// <summary>The checks, the charge, the delivery and the reversal of a purchase, under the object's <see cref="SaleLock"/>.</summary>
        private void ObjectBuyUnderLock(IClientAPI remoteClient, UUID agentID, UUID categoryID, uint localID, byte saleType, int salePrice,
                Scene s, IClientAPI sourceAvatarClient, SceneObjectPart objectPart)
        {
            /////  Prevent purchase spoofing, as well as viewer bugs.  /////
            // Verify that the object is actually for sale
            if (objectPart.ObjectSaleType == (byte)SaleType.Not)
            {
                remoteClient.SendAgentAlertMessage("Purchase failed. The item is not for sale.", false);
                return;
            }
            // Verify that the viewer sale type actually matches the correct sale type of the object
            if (saleType != objectPart.ObjectSaleType)
            {
                remoteClient.SendAgentAlertMessage("Purchase failed.  The sale type does not match.", false);
                return;
            }
            // Verify that the buyer is paying the correct amount
            if (salePrice != objectPart.SalePrice)
            {
                remoteClient.SendAgentAlertMessage("Purchase failed.  The payment price does not match the sale price.", false);
                return;
            }

            // An object deeded to a group has a group for an owner, and a group has no account to pay (a free one pays nobody).
            if (salePrice > 0 && objectPart.ParentGroup.RootPart.IsGroupDeeded)
            {
                remoteClient.SendAgentAlertMessage("Purchase failed. " + GroupOwnedObjectRefusal, false);
                return;
            }

            string objName = objectPart.ParentGroup.RootPart.Name;
            Vector3 pos = objectPart.AbsolutePosition;
            int posx = (int)(pos.X + 0.5);
            int posy = (int)(pos.Y + 0.5);
            int posz = (int)(pos.Z + 0.5);
            string transDesc = String.Format("{0} in {1} at <{2},{3},{4}>", objName, objectPart.ParentGroup.Scene.RegionInfo.RegionName, posx, posy, posz);

            string sourceAlertText = "Purchased " + objName + " for " + CurrencySymbol + salePrice;
            string destAlertText = resolveAgentName(agentID) + " paid you " + CurrencySymbol + salePrice + " via " + objName;

            int transType = (int)MoneyTransactionType.ObjectSale;
            UUID transID = UUID.Zero;
            UUID originalOwnerID = objectPart.OwnerID;  // the seller: the owner changes when the object is sold as the original

            TransactionInfoBlock transInfo = new TransactionInfoBlock();
            transInfo.Amount = salePrice;
            transInfo.TransactionType = transType;
            transInfo.SourceID = remoteClient.AgentId;
            transInfo.DestID = originalOwnerID;
            transInfo.IsSourceGroup = false;
            transInfo.IsDestGroup = false;
            transInfo.ItemDescription = Util.StringToBytes256(objName);

            if (agentID == originalOwnerID)
            {
                // we'll let them test the buy, but nothing happens money wise.
                if (!ObjectDelivery(s, remoteClient, categoryID, localID, saleType))
                    return;
                sourceAvatarClient.SendBlueBoxMessage(agentID, String.Empty, sourceAlertText);
                return;
            }

            if (salePrice == 0)
            {
                // We need to add a counter here for Freebies thus bypassing the DB for transactions cause
                // Freebies are a pain to have to track in the transaction history.
                if (!ObjectDelivery(s, remoteClient, categoryID, localID, saleType))
                    return;
            }
            else
            {
                // Every check on the sale first, then the charge, then the delivery: nothing is handed over that was not paid for, and nothing is paid
                // for that cannot be handed over. A delivery that fails after the charge is reversed below.
                if (!s.CheckObjectBuy(remoteClient, localID, saleType))
                    return;

                MoneyMove move = Transfer(remoteClient.AgentId, originalOwnerID, salePrice, transType, transDesc, retryOnDeadlock: true);
                if (!move.Paid)
                {
                    remoteClient.SendAgentAlertMessage("The payment for " + objName + " could not be made. " + RefusalText(move.Outcome), false);
                    return;
                }
                transID = move.Id;

                bool delivered = false;
                try
                {
                    delivered = ObjectDelivery(s, remoteClient, categoryID, localID, saleType);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[CURRENCY]: the delivery of a bought object threw after the buyer was charged: {0}", e.GetType().Name);
                }

                if (!delivered)
                {
                    ReverseSale(remoteClient, objectPart.UUID, originalOwnerID, salePrice, transDesc, move);
                    return;
                }
            }
            AfterPayment("the notices of a purchase", () =>
            {
                SendMoneyBalanceTransaction(sourceAvatarClient, transID, true, sourceAlertText, transInfo);

                // the seller (not the object's new owner)
                IClientAPI destAvatarClient = LocateClientObject(originalOwnerID);
                if (destAvatarClient != null)
                    SendMoneyBalanceTransaction(destAvatarClient, transID, true, destAlertText, transInfo);
            });
        }

        /// <summary>
        /// A sale was charged and could not be delivered: the payment goes back from the seller to the buyer as a refund, <b>even if that puts the seller below zero</b> (he was paid for a sale that did not
        /// happen and may have spent it already; the buyer is not left short because of that; no row lock is held while the delivery runs, so the money was the seller's to spend in between). It is logged
        /// at Error whether or not the refund worked, and the buyer is told which. A refund that fails is for someone to put right by hand, and the buyer is told to report it.
        /// </summary>
        private void ReverseSale(IClientAPI buyer, UUID objectId, UUID seller, int price, string description, MoneyMove charge)
        {
            MoneyMove back = Transfer(seller, buyer.AgentId, price, (int)MoneyTransactionType.RefundPurchase, "Refund: " + description, retryOnDeadlock: true, allowOverdraw: true);
            if (back.Paid)
            {
                m_log.ErrorFormat("[CURRENCY]: object {0} was charged to {1} (transaction {2}) and could not be delivered; the payment was refunded (transaction {3})", objectId, buyer.AgentId, charge.Number, back.Number);
                AfterPayment("the refund notice", () => buyer.SendAgentAlertMessage("The purchase could not be completed. Your payment of " + CurrencySymbol + price + " has been refunded.", false));
            }
            else
            {
                m_log.ErrorFormat("[CURRENCY]: object {0} was charged to {1} (transaction {2}), could not be delivered, and the refund of {3} FAILED ({4}): put it right by hand", objectId, buyer.AgentId, charge.Number, price, back.Outcome);
                AfterPayment("the failed-refund notice", () => buyer.SendAgentAlertMessage("The purchase could not be completed and your payment could not be refunded. Please report this to the grid operator (transaction " + charge.Number + ").", false));
            }
            SendMoneyBalance(buyer);
        }

        // This method is called after LandManagementModule's handleLandValidationRequest() method has performed that.
        // All land-related validation belongs there.
        private void ValidateLandBuy(Object osender, EventManager.LandBuyArgs e)
        {
            // internal system parameters (validated)
//            Scene scene = (Scene)osender;
            if (e.landValidated && e.parcel != null)
            {
                UUID sourceClientID = e.agentId;    // this viewer parameter has been validated by LLCV
                long avatarFunds = getCurrentBalance(sourceClientID);
                LandData parcel = e.parcel.landData;

                UUID destClientID = parcel.OwnerID;
                int transAmount = parcel.SalePrice;
                if (avatarFunds >= transAmount)
                    e.economyValidated = true;
            }
        }

        private void processLandBuy(Object osender, EventManager.LandBuyArgs e)
        {
            if (e.transactionID != 0)
            {
                // Not sure what this error is, duplicate purchase request for if the packet comes in a second time?
                return;
            }
            e.transactionID = Util.UnixTimeSinceEpoch();

            // This method should not do any additional validation.
            // Any required validation should have been performed either
            // in LandManagementModule handleLandValidationRequest() or
            // in ValidateLandBuy above.

            int transType = (int)MoneyTransactionType.LandSale;
            string transDesc = "Land purchase";
            UUID sourceClientID = e.agentId;

            IClientAPI sourceClient = LocateClientObject(sourceClientID);

            if (!e.economyValidated)
            {
                if (sourceClient != null)
                    sourceClient.SendAgentAlertMessage("Could not validate user account balance for purchase.", false);
                return;
            }
            if ((e.parcel == null) || (!e.landValidated))
                return;

            // The parcel as validated is the parcel as it is now: one that changed hands since (another buyer, its owner) is not charged for.
            if (e.parcel.landData.OwnerID != e.originalParcelOwner)
            {
                if (sourceClient != null)
                    sourceClient.SendAgentAlertMessage("That parcel is no longer for sale by the same owner. You have not been charged.", false);
                return;
            }

            LandData parcel = e.parcel.landData;
            int transAmount = e.originalParcelPrice;
            UUID transID = UUID.Zero;
            UUID destClientID = e.originalParcelOwner;
            IClientAPI destClient = LocateClientObject(destClientID);

            // Pick a spot inside the parcel. Since blocks are 4x4, pick a spot 2m inside the bottom corner block.
            Vector3 pos = parcel.AABBMin;
            pos = pos.WithX(pos.X + 2);
            pos = pos.WithY(pos.Y + 2);
            transDesc += " at " + e.parcel.regionName + " (" + pos.X + "," + pos.Y + "): " + parcel.Name;
            // limit the result to 255 for the db storage
            if (transDesc.Length > 255)
                transDesc = TextLimits.TruncateUtf16(transDesc, 255);

            // requires 2 users: source and dest clients must both be users (not groups, not same)
            MoneyMove move = Transfer(sourceClientID, destClientID, transAmount, transType, transDesc, retryOnDeadlock: true);
            if (!move.Paid)
            {
                if (sourceClient != null)
                    sourceClient.SendAgentAlertMessage("The parcel could not be paid for. " + RefusalText(move.Outcome), false);
                return;
            }
            transID = move.Id;
            e.amountDebited = transAmount;   // the land module transfers the parcel on this and on nothing else

            TransactionInfoBlock transInfo = new TransactionInfoBlock();
            transInfo.Amount = transAmount;
            transInfo.TransactionType = transType;
            transInfo.ItemDescription = Util.StringToBytes256(transDesc);
            transInfo.SourceID = sourceClientID;
            transInfo.IsSourceGroup = false;
            transInfo.DestID = e.originalParcelOwner;
            if (e.originalIsGroup)
            {
                // not currently supported (blocked in LandManagementModule handleLandValidationRequest())
                // unless price is 0, because a group is no account that Transfer above could pay.
                transInfo.IsDestGroup = true;
            }
            else
            {
                transInfo.IsDestGroup = false;
            }

            // The parcel is charged for: its notices cannot stop it changing hands (the land module acts on amountDebited, after this handler returns).
            AfterPayment("the notices of a parcel purchase", () =>
            {
                if (sourceClient != null)
                {
                    string destName = resolveAgentName(destClientID);
                    if (String.IsNullOrEmpty(destName)) destName = "a group (or unknown user)";
                    string sourceText = "You paid " + CurrencySymbol + transAmount + " to " + destName + " for a parcel of land.";
                    SendMoneyBalanceTransaction(sourceClient, transID, true, sourceText, transInfo);
                }
                if (destClient != null)
                {
                    string destName = resolveAgentName(sourceClientID);
                    if (String.IsNullOrEmpty(destName)) destName = "a group (or unknown user)";
                    string destText = "You were paid " + CurrencySymbol + transAmount + " by " + destName + " for a parcel of land.";
                    SendMoneyBalanceTransaction(destClient, transID, true, destText, transInfo);
                }
            });
        }

        public bool AmountCovered(UUID agentID, int amount)
        {
            if (amount <= 0)
                return true;    // allow users with 0 or negative balance to buy freebies

            long avatarFunds = getCurrentBalance(agentID);
            return avatarFunds >= amount;
        }

        public void requestPayPrice(IClientAPI client, UUID objectID)
        {
            Scene scene = LocateSceneClientIn(client.AgentId);
            if (scene == null)
                return;

            SceneObjectPart task = scene.GetSceneObjectPart(objectID);
            if (task == null)
                return;
            SceneObjectGroup group = task.ParentGroup;
            SceneObjectPart root = group.RootPart;

            client.SendPayPrice(objectID, root.PayPrice);
        }

        #region AvatarCurrency Helper Functions

        private SceneObjectPart findPrim(UUID objectID)
        {
            lock (m_scenel)
            {
                foreach (Scene s in m_scenel.Values)
                {
                    SceneObjectPart part = s.GetSceneObjectPart(objectID);
                    if (part != null)
                    {
                        return part;
                    }
                }
            }
            return null;
        }

        private string resolveAgentName(UUID agentID)
        {
            // try avatar username surname
            Scene scene = GetRandomScene();
            string name = scene.CommsManager.UserService.Key2Name(agentID,false);
            if (String.IsNullOrEmpty(name))
                m_log.ErrorFormat("[MONEY]: Could not resolve user {0}", agentID);

            return name;
        }

        public Scene GetRandomScene()
        {
            lock (m_scenel)
            {
                foreach (Scene rs in m_scenel.Values)
                    return rs;
            }
            return null;
        }

        private Scene LocateSceneClientIn(UUID AgentId)
        {
            lock (m_scenel)
            {
                foreach (Scene _scene in m_scenel.Values)
                {

                    ScenePresence tPresence = _scene.GetScenePresence(AgentId);
                    if (tPresence != null)
                    {
                        if (!tPresence.IsChildAgent)
                        {
                            return _scene;
                        }
                    }
                }
            }
            return null;
        }

        private IClientAPI LocateClientObject(UUID AgentID)
        {
            ScenePresence tPresence = null;
            IClientAPI rclient = null;

            lock (m_scenel)
            {
                foreach (Scene _scene in m_scenel.Values)
                {
                    tPresence = _scene.GetScenePresence(AgentID);
                    if (tPresence != null)
                    {
                        if (!tPresence.IsChildAgent)
                        {
                            rclient = tPresence.ControllingClient;
                        }
                    }
                    if (rclient != null)
                    {
                        return rclient;
                    }
                }
            }
            return null;
        }
    }

        #endregion

}

// Transaction types, from https://lists.secondlife.com/pipermail/sldev-commits/2009-September.txt

/*
+class MoneyTransactionType(object):
+    String.Empty" Money transaction type constants String.Empty"
+
+    Null                   = 0
+
+# Codes 1000-1999 reserved for one-time charges
+    ObjectClaim            = 1000
+    LandClaim              = 1001
+    GroupCreate            = 1002
+    ObjectPublicClaim      = 1003
+    GroupJoin              = 1004 # May be moved to group transactions eventually
+    TeleportCharge         = 1100 # FF not sure why this jumps to 1100...
+    UploadCharge           = 1101
+    LandAuction            = 1102
+    ClassifiedCharge       = 1103
+
+# Codes 2000-2999 reserved for recurrent charges
+    ObjectTax              = 2000
+    LandTax                = 2001
+    LightTax               = 2002
+    ParcelDirFee           = 2003
+    GroupTax               = 2004 # Taxes incurred as part of group membership
+    ClassifiedRenew        = 2005
+
+# Codes 3000-3999 reserved for inventory transactions
+    GiveInventory          = 3000
+
+# Codes 5000-5999 reserved for transfers between users
+    ObjectSale             = 5000
+    Gift                   = 5001
+    LandSale               = 5002
+    ReferBonus             = 5003
+    InventorySale          = 5004
+    RefundPurchase         = 5005
+    LandPassSale           = 5006
+    DwellBonus             = 5007
+    PayObject              = 5008
+    ObjectPays             = 5009
+
+# Codes 6000-6999 reserved for group transactions
+#   GroupJoin              = 6000  # reserved for future use
+    GroupLandDeed          = 6001
+    GroupObjectDeed        = 6002
+    GroupLiability         = 6003
+    GroupDividend          = 6004
+    MembershipDues         = 6005
+
+# Codes 8000-8999 reserved for one-type credits
+    ObjectRelease          = 8000
+    LandRelease            = 8001
+    ObjectDelete           = 8002
+    ObjectPublicDecay      = 8003
+    ObjectPublicDelete     = 8004
+
+# Code 9000-9099 reserved for usertool transactions
+    LindenAdjustment       = 9000
+    LindenGrant            = 9001
+    LindenPenalty          = 9002
+    EventFee               = 9003
+    EventPrize             = 9004
+
+# Codes 10000-10999 reserved for stipend credits
+    StipendBasic           = 10000
+    StipendDeveloper       = 10001
+    StipendAlways          = 10002
+    StipendDaily           = 10003
+    StipendRating          = 10004
+    StipendDelta           = 10005
+
+class TransactionFlags(object):
+    Null = 0
+    SourceGroup = 1
+    DestGroup = 2
+    OwnerGroup = 4
+    SimultaneousContribution = 8
+    SimultaneousContributionRemoval = 16

*/
